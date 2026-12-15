namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels;

internal enum GuestLevelPhase
{
    InitialLoading,
    Ready,
    WaitingForServer,
    LoadingNative,
    SyncingWorld,
}

/// <summary>
/// Game-thread rules for level phases, accepted epochs and native callback identities.
/// </summary>
internal sealed class GuestLevelTransition
{
    private object? nativeTransition;
    private int commandedEpoch = -1;

    public GuestLevelPhase Phase { get; private set; } = GuestLevelPhase.InitialLoading;
    public long Generation { get; private set; } = 1;
    public bool IsStopped { get; private set; }
    public string? TargetLevelId { get; private set; }
    public int MinimumEpochExclusive { get; private set; } = -1;
    public int CandidateEpoch { get; private set; } = -1;
    public int AcceptedEpoch { get; private set; } = -1;
    public int ExpectedEpoch { get; private set; } = -1;

    public bool CanTickWorld => !this.IsStopped && this.Phase is
        GuestLevelPhase.Ready or GuestLevelPhase.WaitingForServer or GuestLevelPhase.SyncingWorld;

    public bool CanUploadFrames => !this.IsStopped
        && (this.Phase is GuestLevelPhase.Ready or GuestLevelPhase.WaitingForServer
            || (this.Phase == GuestLevelPhase.SyncingWorld
                && this.AcceptedEpoch > this.MinimumEpochExclusive
                && this.AcceptedEpoch >= this.CandidateEpoch));

    public bool CanRecordActions => !this.IsStopped && this.Phase == GuestLevelPhase.Ready;

    public bool CanAcceptWorldFramesForEpoch(int epoch)
    {
        var isStoppedOrEpochIsNegative = this.IsStopped || epoch < 0;
        if (isStoppedOrEpochIsNegative)
        {
            return false;
        }
        return this.Phase switch
        {
            GuestLevelPhase.Ready => epoch == this.AcceptedEpoch,
            GuestLevelPhase.WaitingForServer => epoch == this.MinimumEpochExclusive,
            GuestLevelPhase.SyncingWorld => (this.ExpectedEpoch < 0 || epoch == this.ExpectedEpoch)
                && epoch > this.MinimumEpochExclusive
                && epoch >= this.CandidateEpoch && epoch >= this.AcceptedEpoch,
            _ => false,
        };
    }

    /// <summary>Records metadata only; observing a future epoch never starts a world or permits upload.</summary>
    public bool ObserveServerEpoch(int epoch)
    {
        var isUnexpectedEpoch = this.ExpectedEpoch >= 0 && (this.Phase is GuestLevelPhase.LoadingNative or GuestLevelPhase.SyncingWorld)
            && epoch != this.ExpectedEpoch;
        if (isUnexpectedEpoch)
        {
            return false;
        }

        var floor = Math.Max(this.MinimumEpochExclusive, this.AcceptedEpoch);
        var isOldEpoch = this.IsStopped || epoch < 0 || epoch <= floor || epoch <= this.CandidateEpoch;
        if (isOldEpoch)
        {
            return false;
        }
        this.CandidateEpoch = epoch;
        return true;
    }

    public bool TryCompleteInitialLoad(long generation, string levelId)
    {
        var cannotCompleteInitialLoad = !this.IsCurrent(generation) || this.Phase != GuestLevelPhase.InitialLoading
            || string.IsNullOrEmpty(levelId);
        if (cannotCompleteInitialLoad)
        {
            return false;
        }
        this.TargetLevelId = levelId;
        this.Phase = GuestLevelPhase.SyncingWorld;
        return true;
    }

    public bool TryBeginWaitingForServer(string levelId, int currentEpoch, out long generation)
    {
        generation = this.Generation;
        var cannotBeginWaitingForServer = this.IsStopped || this.Phase != GuestLevelPhase.Ready
            || currentEpoch != this.AcceptedEpoch || string.IsNullOrEmpty(levelId);
        if (cannotBeginWaitingForServer)
        {
            return false;
        }
        this.ExpectedEpoch = -1;
        this.BeginTransition(currentEpoch);
        this.TargetLevelId = levelId;
        this.Phase = GuestLevelPhase.WaitingForServer;
        generation = this.Generation;
        return true;
    }

    public bool TryAuthorizeServerTransition(int fromEpoch, int epoch, int currentEpoch)
    {
        var cannotAuthorizeServerTransition = this.IsStopped || fromEpoch < 1 || epoch <= fromEpoch || epoch <= this.commandedEpoch
            || fromEpoch != currentEpoch;
        if (cannotAuthorizeServerTransition)
        {
            return false;
        }

        var isCommandForDifferentWorld = this.Phase == GuestLevelPhase.Ready && fromEpoch != this.AcceptedEpoch;
        if (isCommandForDifferentWorld)
        {
            return false;
        }

        var isCommandForDifferentVote = this.Phase == GuestLevelPhase.WaitingForServer && fromEpoch != this.MinimumEpochExclusive;
        if (isCommandForDifferentVote)
        {
            return false;
        }

        var phaseMatchesRange = this.Phase is not (GuestLevelPhase.Ready or GuestLevelPhase.WaitingForServer);
        if (phaseMatchesRange)
        {
            return false;
        }

        this.commandedEpoch = this.ExpectedEpoch = epoch;
        this.CandidateEpoch = epoch;
        return true;
    }

    public bool TryBeginNativeTransition(
        string levelId, int currentEpoch, object transition, out long generation)
    {
        generation = this.Generation;
        var cannotBeginNativeTransition = this.IsStopped || transition == null || string.IsNullOrEmpty(levelId);
        if (cannotBeginNativeTransition)
        {
            return false;
        }
        var canBeginFromReadyWorld = this.Phase == GuestLevelPhase.Ready && currentEpoch == this.AcceptedEpoch;
        if (canBeginFromReadyWorld)
        {
            this.BeginTransition(currentEpoch);
        }
        else
        {
            var cannotBeginNativeTransitionNow = this.Phase != GuestLevelPhase.WaitingForServer || currentEpoch != this.MinimumEpochExclusive;
            if (cannotBeginNativeTransitionNow)
            {
                return false;
            }
        }

        // The server's selection may differ from this player's vote.
        this.TargetLevelId = levelId;
        this.nativeTransition = transition;
        this.Phase = GuestLevelPhase.LoadingNative;
        generation = this.Generation;
        return true;
    }

    public bool TryCompleteNativeLoad(long generation, object transition, string levelId)
    {
        var cannotCompleteNativeLoad = !this.IsCurrent(generation) || this.Phase != GuestLevelPhase.LoadingNative
            || !ReferenceEquals(transition, this.nativeTransition)
            || !string.Equals(levelId, this.TargetLevelId, StringComparison.Ordinal);
        if (cannotCompleteNativeLoad)
        {
            return false;
        }
        this.nativeTransition = null;
        this.Phase = GuestLevelPhase.SyncingWorld;
        return true;
    }

    /// <summary>Called only after the receiver accepts an epoch, before upload/command state advances.</summary>
    public bool TryAcceptWorldEpoch(long generation, int epoch)
    {
        var cannotAcceptEpoch = !this.IsCurrent(generation) || !this.CanAcceptWorldFramesForEpoch(epoch);
        if (cannotAcceptEpoch)
        {
            return false;
        }
        var phaseMatchesSyncingWorld = this.Phase == GuestLevelPhase.SyncingWorld;
        if (phaseMatchesSyncingWorld)
        {
            this.AcceptedEpoch = epoch;
        }
        return true;
    }

    public bool TryCompleteBaseline(long generation, int epoch)
    {
        var cannotAcceptBaseline = !this.IsCurrent(generation) || this.Phase != GuestLevelPhase.SyncingWorld
            || epoch != this.AcceptedEpoch || epoch <= this.MinimumEpochExclusive
            || epoch < this.CandidateEpoch;
        if (cannotAcceptBaseline)
        {
            return false;
        }
        this.Phase = GuestLevelPhase.Ready;
        this.CandidateEpoch = -1;
        return true;
    }

    public void Stop()
    {
        if (this.IsStopped)
        {
            return;
        }
        this.IsStopped = true;
        this.Generation++;
        this.TargetLevelId = null;
        this.nativeTransition = null;
    }

    private bool IsCurrent(long generation) => !this.IsStopped && generation == this.Generation;

    private void BeginTransition(int epoch)
    {
        this.Generation++;
        this.MinimumEpochExclusive = epoch;
        this.AcceptedEpoch = -1;
        var candidateEpochAtMostEpoch = this.CandidateEpoch <= epoch;
        if (candidateEpochAtMostEpoch)
        {
            this.CandidateEpoch = -1;
        }
        this.nativeTransition = null;
    }
}
