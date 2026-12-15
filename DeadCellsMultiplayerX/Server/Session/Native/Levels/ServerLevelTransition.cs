namespace DeadCellsMultiplayerX.Server.Session.Native.Levels;

using DeadCellsMultiplayerX.Contracts.Levels;
using Microsoft.VisualStudio.Threading;
using Serilog;

/// <summary>Validates connection votes and dispatches one transition per world.</summary>
internal sealed class ServerLevelTransition(ServerGameSession session, ServerLevelLoader levels, ILogger logger)
{
    private LevelVoteRound? round;
    private bool committing;

    public async Task SubmitLevelVoteAsync(string connectionGuid, LevelVote? vote)
    {
        await session.GameContext;
        ObjectDisposedException.ThrowIf(session.IsDisposed, session);
        if (vote == null)
        {
            return;
        }
        var invalidVote = string.IsNullOrWhiteSpace(vote.NextLevelID)
            || (!string.IsNullOrEmpty(vote.PlyerID) && vote.PlyerID != connectionGuid);
        if (invalidVote)
        {
            logger.Warning("Invalid level vote from {Guid}", connectionGuid);
            return;
        }
        var world = levels.World;
        var staleVote = this.committing || world is not { IsRunning: true } || vote.Epoch != world.Epoch;
        if (staleVote)
        {
            logger.Debug("Ignoring level vote: guid={Guid} epoch={Epoch}, current={Current}",
                connectionGuid, vote.Epoch, levels.Epoch);
            return;
        }
        var participants = session.Guests.Connected
            .Select(guest => guest.ConnectionGuid).ToArray();
        if (!participants.Contains(connectionGuid, StringComparer.Ordinal))
        {
            return;
        }

        this.round ??= new(vote.Epoch, participants);
        var roundEpochDiffersFromVoteEpoch = this.round.Epoch != vote.Epoch;
        if (roundEpochDiffersFromVoteEpoch)
        {
            throw new InvalidOperationException("Vote round outlived its world.");
        }

        if (!this.round.TryRecord(connectionGuid, vote.NextLevelID, out var reason))
        {
            logger.Debug("Level vote ignored for {Guid}: {Reason}", connectionGuid, reason);
            return;
        }
        if (this.round.TryChoose(out var levelId))
        {
            await this.CommitAsync(levelId, session.DisposeToken);
        }
    }

    public void OnGuestRemoved(string guid)
    {
        session.VerifyGameThread();
        if (session.IsDisposed || this.committing || this.round == null)
        {
            return;
        }

        this.round.Remove(guid);
        if (this.round.IsEmpty)
        {
            this.round = null;
        }
        else if (this.round.TryChoose(out var levelId))
        {
            _ = this.ObserveDisconnectTransitionAsync(this.CommitAsync(levelId, session.DisposeToken));
        }

    }

    public async ValueTask ForceLevelAsync(string levelId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(levelId);
        await session.GameContext;
        ObjectDisposedException.ThrowIf(session.IsDisposed, session);
        cancellationToken.ThrowIfCancellationRequested();
        var committingOrHasRound = this.committing || this.round != null;
        if (committingOrHasRound)
        {
            throw new InvalidOperationException("Cannot force a level while voting or transitioning.");
        }

        await this.CommitAsync(levelId, cancellationToken);
    }

    private async Task CommitAsync(string levelId, CancellationToken cancellationToken)
    {
        this.committing = true;
        try
        {
            await levels.EnterNextLevelAsync(levelId, cancellationToken);
        }
        finally
        {
            this.round = null;
            this.committing = false;
        }
    }

    // Connection removal is synchronous; the level loader owns and joins the actual world operation.
    private async Task ObserveDisconnectTransitionAsync(Task transition)
    {
        try
        { await transition; }
        catch (OperationCanceledException) when (session.IsDisposed) { }
        catch (Exception ex) { logger.Error(ex, "Level transition after disconnect failed"); }
    }
}
