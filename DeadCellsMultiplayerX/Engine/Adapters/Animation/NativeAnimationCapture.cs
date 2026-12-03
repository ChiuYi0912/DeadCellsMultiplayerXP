namespace DeadCellsMultiplayerX.Engine.Adapters.Animation;

using System.Runtime.CompilerServices;
using dc.libs.heaps.slib;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Hooks.Shared;

/// <summary>Observes native animation updates for sprites sampled by the current session or world.</summary>
internal sealed class NativeAnimationCapture(Func<long> getTime, Func<bool>? canObserve = null)
{
    private readonly ConditionalWeakTable<AnimManager, SpriteAnimationCapture> sprites = [];
    private long lastPlaybackId;

    public void RegisterHooks(HookGroup hooks) => hooks.Subscribe(
        () => Hook_AnimManager._update += this.Hook_AnimManager__update,
        () => Hook_AnimManager._update -= this.Hook_AnimManager__update);

    public AnimationSnapshot? Capture(HSprite sprite, LevelKey level, long nowMs)
    {
        var manager = sprite.get_anim();
        if (manager == null || manager.destroyed)
        {
            return null;
        }

        if (!this.sprites.TryGetValue(manager, out var capture))
        {
            capture = new SpriteAnimationCapture(sprite);
            this.sprites.Add(manager, capture);
        }

        return capture.Capture(manager, level, nowMs, ref this.lastPlaybackId);
    }

    public void Clear() => this.sprites.Clear();

    private void Hook_AnimManager__update(Hook_AnimManager.orig__update orig, AnimManager self, double dt)
    {
        orig(self, dt);
        if (this.sprites.TryGetValue(self, out var capture) && !self.destroyed && canObserve?.Invoke() != false)
        {
            capture.Observe(self, getTime(), ref this.lastPlaybackId);
        }
    }
}
