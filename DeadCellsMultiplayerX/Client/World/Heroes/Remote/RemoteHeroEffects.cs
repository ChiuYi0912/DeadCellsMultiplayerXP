namespace DeadCellsMultiplayerX.Client.World.Heroes.Remote;

using dc;
using dc.h2d;
using dc.libs.heaps.slib;
using dc.libs.heaps.slib._AnimManager;
using dc.shader;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Networking.Time;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal sealed partial class RemoteHeroEffects(RemoteHero owner)
{
    private const int MaxActiveVisualEffects = 32;
    private readonly RemoteHero owner = owner;
    private readonly List<(HSprite Sprite, long ExpiresAtMs)> visualEffects = [];

    public bool Present(ShieldControlledData data)
    {
        if (!this.owner.IsActive || data.Slot is < 0 or > 1)
        {
            return false;
        }
        if (data.Phase == ShieldIntentKind.ParryStart)
        {
            this.PlayParryEffects(withText: false);
        }
        return data.Phase is ShieldIntentKind.HoldStart or ShieldIntentKind.HoldEnd
            or ShieldIntentKind.ParryStart or ShieldIntentKind.ParryEnd;
    }

    public bool Present(MobAttackObservedData data)
    {
        if (!this.owner.IsActive)
        {
            return false;
        }
        if (data.Result is MobAttackResultKind.Blocked or MobAttackResultKind.Parried)
        {
            this.PlayParryEffects(data.Result == MobAttackResultKind.Parried);
        }
        return true;
    }

    public bool Present(HeroEventMessage message, HeroVisualEffectData data)
    {
        if (!this.owner.IsActive || !data.IsValid())
        {
            return false;
        }

        switch (data.Kind)
        {
            case HeroVisualEffectKind.Sprite:
                var sprite = data.Sprite;
                return sprite != null && this.PlaySpriteEffect(message.ServerTimeMs, sprite);
            case HeroVisualEffectKind.Particle:
                var particle = data.Particle;
                return particle != null && this.PlayParticleEffect(message.ServerTimeMs, particle);
            default:
                return false;
        }
    }

    private void PlayParryEffects(bool withText)
    {
        var level = this.owner._level;
        if (level?.fx == null)
        {
            return;
        }
        if (withText)
        {
            _ = this.owner.popText("Parade !".AsHaxeString(), 65535);
        }
        level.fx.shieldParryStart(this.owner, 4480637, null);
        level.fx.frontShieldHit(this.owner, 6921449);
    }

    private bool PlaySpriteEffect(long atMs, HeroSpriteEffect effect)
    {
        var now = this.owner.SyncedTimeMs;
        var ageMs = System.Math.Max(0, now - atMs - SnapshotTiming.INTERPOLATION_DELAY_MS);
        if (ageMs >= HeroVisualEffectData.MaxAgeMs)
        {
            return false;
        }

        var parent = effect.AttachedToHero ? (Object?)this.owner.spr : this.owner._level?.scroller;
        var assets = Assets.Class;
        var library = effect.Atlas switch
        {
            HeroEffectAtlas.Weapon => assets.fxWeapon,
            HeroEffectAtlas.Common => assets.fx,
            HeroEffectAtlas.Enemy => assets.fxEnemy,
            HeroEffectAtlas.GameElements => assets.gameElements,
            _ => null,
        };
        var group = effect.Group.AsHaxeString();
        if (parent == null || library?.groups?.get(group) is not LibGroup clip || clip.anim == null)
        {
            return false;
        }

        var ticksPerSecond = System.Math.Clamp(dc.hxd.Timer.Class.wantedFPS, 1, 240);
        var cursor = effect.Cursor + (ageMs * ticksPerSecond * effect.Speed / 1000);
        if (cursor >= clip.anim.length)
        {
            return false;
        }

        var sprite = new HSprite(library, group, Ref<int>.In(0), null);
        var tracked = false;
        try
        {
            sprite.x = effect.X;
            sprite.y = effect.Y;
            sprite.rotation = effect.Rotation;
            sprite.scaleX = effect.ScaleX;
            sprite.scaleY = effect.ScaleY;
            sprite.alpha = effect.Alpha;
            sprite.blendMode = effect.Blend switch
            {
                HeroEffectBlend.Add => new BlendMode.Add(),
                HeroEffectBlend.AlphaAdd => new BlendMode.AlphaAdd(),
                HeroEffectBlend.SoftAdd => new BlendMode.SoftAdd(),
                _ => new BlendMode.Alpha(),
            };
            var gradient = effect.Gradient;
            if (gradient != null)
            {
                sprite.addShader(new GradientHiLo(gradient.LowColor, gradient.HighColor, gradient.Scale));
            }
            var tint = effect.Tint != 0xFFFFFF ? sprite.color : null;
            if (tint != null)
            {
                tint.x = ((effect.Tint >> 16) & 0xFF) / 255.0;
                tint.y = ((effect.Tint >> 8) & 0xFF) / 255.0;
                tint.z = (effect.Tint & 0xFF) / 255.0;
            }
            var pivotMode = effect.EffectivePivotMode;
            if (pivotMode != HeroEffectPivotMode.AtlasDefault)
            {
                var pivot = sprite.pivot ?? new SpritePivot();
                var usesRatio = pivotMode == HeroEffectPivotMode.Ratio;
                pivot.isUndefined = false;
                pivot.usingFactor = usesRatio;
                if (usesRatio)
                {
                    pivot.centerFactorX = effect.PivotX;
                    pivot.centerFactorY = effect.PivotY;
                }
                else
                {
                    pivot.coordX = effect.PivotX;
                    pivot.coordY = effect.PivotY;
                }
                sprite.pivot = pivot;
            }

            var animation = sprite.get_anim();
            _ = animation.play(group, 1, false);
            if (animation.stack.length == 0 || animation.stack.getDyn(0) is not AnimInstance playing)
            {
                return false;
            }
            var frame = (int)cursor;
            _ = animation.setFrame(frame);
            playing.curFrameCpt = cursor - frame;
            playing.speed = effect.Speed;
            _ = animation.killAfterPlay();
            if (this.visualEffects.Count >= MaxActiveVisualEffects)
            {
                this.RemoveVisualEffect(0);
            }

            parent.addChild(sprite);
            this.visualEffects.Add((sprite, atMs + SnapshotTiming.INTERPOLATION_DELAY_MS + HeroVisualEffectData.MaxAgeMs));
            tracked = true;
            return true;
        }
        finally
        {
            if (!tracked && !sprite.destroyed)
            {
                sprite.remove();
            }
        }
    }

    public void Tick(long nowMs)
    {
        for (var i = this.visualEffects.Count - 1; i >= 0; i--)
        {
            var (sprite, expiresAt) = this.visualEffects[i];
            if (sprite.destroyed || nowMs >= expiresAt)
            {
                this.RemoveVisualEffect(i);
            }
        }
    }

    public void Clear()
    {
        while (this.visualEffects.Count > 0)
        {
            this.RemoveVisualEffect(this.visualEffects.Count - 1);
        }
    }

    private void RemoveVisualEffect(int index)
    {
        var sprite = this.visualEffects[index].Sprite;
        this.visualEffects.RemoveAt(index);
        if (!sprite.destroyed)
        {
            sprite.remove();
        }
    }
}
