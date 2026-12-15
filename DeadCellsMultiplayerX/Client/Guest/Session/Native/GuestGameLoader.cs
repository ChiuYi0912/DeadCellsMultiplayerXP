namespace DeadCellsMultiplayerX.Client.Guest.Session.Native;

using dc.en.inter;
using dc.en.loot;
using dc.pr;
using dc;
using DeadCellsMultiplayerX.Client.Integration.Events;
using DeadCellsMultiplayerX.Gameplay.Doors;
using DeadCellsMultiplayerX.Gameplay.Items;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Gameplay.Loot;
using Microsoft.VisualStudio.Threading;
using ModCore.Events;
using Serilog;

internal sealed class GuestGameLoader : IDisposable
{
    private static readonly ILogger logger = Log.ForContext<GuestGameLoader>();

    private readonly GuestSave save = new();
    private readonly TaskCompletionSource<byte[]> received = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SynchronizationContext gameContext;

    internal Task<Game> Loaded { get; }

    internal GuestGameLoader(SynchronizationContext gameContext, CancellationToken stopToken)
    {
        this.gameContext = gameContext;
        this.Loaded = this.LoadSavedGameAsync(stopToken);
    }

    internal Task LoadOnceAsync(byte[] data)
    {
        this.received.TrySetResult(data);
        return this.Loaded;
    }

    private async Task<Game> LoadSavedGameAsync(CancellationToken cancellationToken)
    {
        var data = await this.received.Task.WaitAsync(cancellationToken);
        await this.gameContext;
        cancellationToken.ThrowIfCancellationRequested();
        this.save.SetSave(data);
        logger.Information("Loading guest game...");
        var main = Main.Class.ME;
        var previousGame = Game.Class.ME;
        main.options.disableLoreRooms = true;
        main.cleanUser();
        main.launchGame(new LaunchMode.LoadSave(), null, null);

        while (true)
        {
            await Task.Delay(1, cancellationToken);
            await this.gameContext;
            cancellationToken.ThrowIfCancellationRequested();
            var game = Game.Class.ME;
            if (game == null)
            {
                continue;
            }

            var saveLoaded = game != previousGame && !main.isLoading
                && game is { curLevel: not null, subLevels: not null, hero: { destroyed: false, initDone: true } };
            if (!saveLoaded)
            {
                continue;
            }

            RemoveEntitiesRecreatedByServer(game);
            EventSystem.BroadcastEvent<IOnGuestSaveLoaded, Game>(game);
            logger.Information("Guest save loaded and ready for replication");
            return game;
        }
    }

    private static void RemoveEntitiesRecreatedByServer(Game game)
    {
        foreach (var level in GameLevels.Loaded(game))
        {
            foreach (var mob in level.Active<dc.en.Mob>().ToArray())
            {
                mob.destroy();
            }

            foreach (var door in DoorReplication.GetDoors(level).ToArray())
            {
                DoorReplication.Destroy(door);
            }

            var equipment = new RoomEquipment(level.map);
            foreach (var drop in level.IncludingSaved<ItemDrop>().Where(equipment.Contains).ToArray())
            {
                drop.destroy();
            }

            foreach (var key in level.Active<PreciousItem>().Where(LootRules.IsDoorKey).ToArray())
            {
                key.destroy();
            }
        }
    }

    public void Dispose() => this.save.Dispose();
}
