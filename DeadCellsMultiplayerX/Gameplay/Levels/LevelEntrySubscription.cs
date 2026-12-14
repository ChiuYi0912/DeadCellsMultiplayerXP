namespace DeadCellsMultiplayerX.Gameplay.Levels;

using dc.cine;
using HaxeProxy.Runtime;

/// <summary>Observes the transition owned by one loader or session generation.</summary>
internal sealed class LevelEntrySubscription : IDisposable
{
    private readonly LevelTransition transition;
    private Action? entered;
    private HlAction? installed;
    private HlAction? previous;

    public LevelEntrySubscription(LevelTransition transition, Action entered)
    {
        this.transition = transition;
        this.entered = entered;
        Hook_LevelTransition.afterTransitionCine += this.BeforeCinematic;
    }

    private void BeforeCinematic(Hook_LevelTransition.orig_afterTransitionCine orig, LevelTransition self)
    {
        // loadNewLevel can assign the DLC intro just before this call. The cinematic
        // reads onEnteredLevel while queuing its walk, climb or jump completion.
        var selfMatchesTransitionAndInstalledIsMissing = self == this.transition && this.entered != null && this.installed == null;
        if (selfMatchesTransitionAndInstalledIsMissing)
        {
            var native = this.previous = self.onEnteredLevel;
            this.installed = new HlAction(() =>
            {
                native?.Invoke();
                var notify = this.entered;
                this.entered = null;
                notify?.Invoke();
            });
            self.onEnteredLevel = this.installed;
        }
        orig(self);
    }

    public void Dispose()
    {
        Hook_LevelTransition.afterTransitionCine -= this.BeforeCinematic;
        this.entered = null;
        var hasInstalledAndOnEnteredLevelMatchesInstalled = this.installed != null && this.transition.onEnteredLevel == this.installed;
        if (hasInstalledAndOnEnteredLevelMatchesInstalled)
        {
            this.transition.onEnteredLevel = this.previous;
        }
    }
}
