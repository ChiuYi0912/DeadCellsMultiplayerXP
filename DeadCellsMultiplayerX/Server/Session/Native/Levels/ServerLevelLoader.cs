namespace DeadCellsMultiplayerX.Server.Session.Native.Levels;

using dc;
using dc.cine;
using dc.pr;
using DeadCellsMultiplayerX.Contracts.Levels;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Server.Events;
using DeadCellsMultiplayerX.Server.Session.Rpc;
using DeadCellsMultiplayerX.Server.Session.World;
using Microsoft.VisualStudio.Threading;
using ModCore.Events;
using ModCore.Utilities;

internal sealed class ServerLevelLoader : IOnServerGuestConnected, IOnServerGuestDisconnected, IDisposable
{
    private sealed record LevelRequest(int FromEpoch, string LevelId);
    private sealed record LevelEntry(Game Game, LevelTransition Transition, string LevelId);

    private readonly ServerGameSession session;
    private readonly ServerDoorKeys doorKeys = new();
    private TaskCompletionSource worldReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<LevelEntry>? entering;
    private LevelEntrySubscription? entry;
    private LevelRequest? request;

    internal ServerLevelTransition Transition { get; }
    internal ServerWorld? World { get; private set; }
    internal int Epoch { get; private set; }
    internal Task Loading { get; private set; } = Task.CompletedTask;

    internal ServerLevelLoader(ServerGameSession session)
    {
        this.session = session;
        this.Transition = new(session, this, session.Logger);
        Hook_LevelTransition.loadNewLevel += this.LoadLevel;
        EventSystem.AddReceiver(this);
    }

    internal void ExpectInitialLevel() => this.entering = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task EnterNextLevelAsync(string levelId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        this.session.DisposeToken.ThrowIfCancellationRequested();
        var busy = !this.Loading.IsCompleted || this.World is not { IsRunning: true };
        if (busy)
        {
            throw new InvalidOperationException("Server world is not ready to change levels.");
        }

        this.World!.Stop();
        this.worldReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        this.entering = new(TaskCreationOptions.RunContinuationsAsynchronously);
        this.request = new(this.Epoch, levelId);
        return this.Loading = this.ChangeLevelAsync(this.request);
    }

    private async Task ChangeLevelAsync(LevelRequest target)
    {
        try
        {
            this.session.Logger.Information("Server entering next level: {LevelId}", target.LevelId);
            var transition = LevelTransition.Class.@goto.Invoke(target.LevelId.AsHaxeString());
            await this.WaitForEntryAsync(transition);
            await this.session.GameContext;
            this.BeginSimulation();
            this.session.Logger.Information("Server entered next level: {LevelId}", target.LevelId);
            EventSystem.BroadcastEvent<IOnServerLevelEntered, LevelTransitionCommand>(new()
            {
                FromEpoch = target.FromEpoch,
                Epoch = this.Epoch,
                LevelId = target.LevelId,
            });
        }
        catch (OperationCanceledException) when (this.session.IsDisposed) { throw; }
        catch (Exception ex)
        {
            this.session.Logger.Error(ex, "Changing server level failed");
            this.session.Dispose();
            throw;
        }
    }

    private void LoadLevel(Hook_LevelTransition.orig_loadNewLevel orig, LevelTransition transition)
    {
        var mainLevel = transition.mainId != null || transition.heroPosAfterBossRuneReload != null;
        if (mainLevel && this.entering is { } entering)
        {
            var levelId = transition.mainId?.ToString() ?? Game.Class.ME.curLevel?.map?.id?.ToString()
                ?? throw new InvalidOperationException("Missing main level ID.");
            var wrongLevel = this.request != null && levelId != this.request.LevelId;
            if (wrongLevel)
            {
                throw new InvalidOperationException("Native transition does not match the requested level.");
            }

            this.World?.Dispose();
            this.session.DisposeToken.ThrowIfCancellationRequested();
            this.World = new(() => this.session.Clock.Now, ++this.Epoch, this.doorKeys);
            foreach (var guest in this.session.Guests.Connected.ToArray())
            {
                this.OnServerGuestConnected(guest);
            }
            this.entry?.Dispose();
            this.entry = new(transition, () => entering.TrySetResult(new(Game.Class.ME, transition, levelId)));
        }
        orig(transition);
    }

    internal async Task WaitForEntryAsync(LevelTransition? expected = null)
    {
        var token = this.session.DisposeToken;
        var entered = await this.entering!.Task.WaitAsync(token).ConfigureAwait(false);
        await this.session.GameContext;
        token.ThrowIfCancellationRequested();
        var wrongEntry = expected != null && (!ReferenceEquals(expected, entered.Transition)
            || entered.LevelId != this.request!.LevelId);
        if (wrongEntry)
        {
            throw new InvalidOperationException("Observed a different native transition.");
        }

        // onEnteredLevel can precede native Hero initialization.
        while (true)
        {
            var game = Game.Class.ME;
            var ready = ReferenceEquals(game, entered.Game) && game?.curLevel != null && game.subLevels != null
                && game.hero is { destroyed: false, initDone: true } && !Main.Class.ME.isLoading;
            if (ready)
            {
                break;
            }
            await Task.Delay(1, token).ConfigureAwait(false);
            await this.session.GameContext;
            token.ThrowIfCancellationRequested();
        }
        this.entry!.Dispose();
        this.entry = null;
        this.entering = null;
    }

    internal void BeginSimulation()
    {
        this.session.DisposeToken.ThrowIfCancellationRequested();
        var world = this.World ?? throw new InvalidOperationException("Missing server world.");
        world.BeginSimulation(Game.Class.ME);
        this.request = null;
        this.worldReady.TrySetResult();
    }

    public void OnServerGuestConnected(ServerGuestConnection guest)
        => this.World?.AddGuest(guest.ConnectionGuid, guest.RequestClientFrames);

    public void OnServerGuestDisconnected(string guid)
    {
        this.World?.RemoveGuest(guid);
        this.Transition.OnGuestRemoved(guid);
    }

    internal async Task<T> ReadWorldAsync<T>(Func<ServerWorld, T> read, CancellationToken token)
    {
        // RPCs run on the game thread. Re-select the world there after every transition.
        while (this.World is not { IsRunning: true })
        {
            await this.worldReady.Task.WaitAsync(token).ConfigureAwait(false);
            await this.session.GameContext;
            token.ThrowIfCancellationRequested();
        }
        return read(this.World);
    }

    public void Dispose()
    {
        EventSystem.RemoveReceiver(this);
        Hook_LevelTransition.loadNewLevel -= this.LoadLevel;
        this.entry?.Dispose();
        this.entering = null;
        this.World?.Dispose();
        this.World = null;
    }
}
