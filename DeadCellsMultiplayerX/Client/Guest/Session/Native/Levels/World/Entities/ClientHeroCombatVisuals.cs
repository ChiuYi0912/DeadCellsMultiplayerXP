namespace DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;

using System.Diagnostics.CodeAnalysis;
using dc.h2d;
using dc.libs.heaps.slib;
using dc;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Animation;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Frames;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Gameplay.Levels;
using DeadCellsMultiplayerX.Networking.Time;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using MessagePack;
using ModCore.Utilities;

internal sealed class ClientHeroCombatVisuals(string localGuid, WorldFrameHistory history, ClientEntityStore store) : IClientEntityKindHandler
{
    internal const string GameElementsAtlas = "atlas/gameElements.atlas";
    internal const string CommonFxAtlas = "atlas/fxCommon.atlas";
    internal const string WeaponFxAtlas = "atlas/fxWeapon.atlas";
    internal const string EnemyFxAtlas = "atlas/fxEnemy.atlas";
    internal const string DisplaceFxAtlas = "atlas/fxDisplace.atlas";

    private readonly Dictionary<uint, Visual> sprites = [];
    private double frameTimeMs;

    private sealed class Visual(HSprite sprite)
    {
        public HSprite Sprite { get; } = sprite;
        public SpriteAnimationPlayer Animation { get; } = new();
        public HeroCombatVisualState? Style { get; set; }
        public double FirstFrameMs { get; set; } = -1;
        public double RemoveAtMs { get; set; } = double.PositiveInfinity;
    }

    public EntityKind Kind => EntityKind.HeroCombatVisual;

    public bool ShouldTrack(EntitySpawn spawn)
        => TryReadSpawn(spawn, out var appearance) && appearance.OwnerGuid != localGuid;

    public bool TryCreate(EntitySpawn spawn, [NotNullWhen(true)] out HaxeProxyBase? native)
    {
        native = null;
        if (!TryReadSpawn(spawn, out var appearance))
        {
            return false;
        }

        var level = GameLevels.ResolveLevel(dc.pr.Game.Class.ME, spawn.LevelId, spawn.SubLevelIndex);
        var scroller = level?.scroller;
        if (scroller == null)
        {
            return false;
        }
        HSprite? parent = null;
        var parentNetIdIsNonzero = appearance.ParentNetId != 0;
        if (parentNetIdIsNonzero)
        {
            var record = store.GetRecord(appearance.ParentNetId);
            if (record?.Kind != this.Kind || record.LevelKey != new LevelKey(spawn.LevelId, spawn.SubLevelIndex)
                || store.Get(appearance.ParentNetId) is not HSprite { destroyed: false } parentSprite)
            {
                return false;
            }
            parent = parentSprite;
        }
        var assets = Assets.Class;
        var library = appearance.Atlas switch
        {
            GameElementsAtlas => assets.gameElements,
            CommonFxAtlas => assets.fx,
            WeaponFxAtlas => assets.fxWeapon,
            EnemyFxAtlas => assets.fxEnemy,
            DisplaceFxAtlas => assets.fxDisplace,
            _ => FindCachedAtlas(appearance.Atlas.AsHaxeString(), markUsed: true),
        };
        var group = appearance.Group.AsHaxeString();
        var cannotCreateNow = library?.groups?.get(group) is not LibGroup clip || clip.frames == null
            || appearance.Frame >= clip.frames.length || clip.frames.getDyn(appearance.Frame) is not FrameData;
        if (cannotCreateNow)
        {
            return false;
        }

        var sprite = new HSprite(library, group, Ref<int>.In(appearance.Frame), null);
        sprite.set_visible(false);
        if (parent != null)
        {
            parent.addChild(sprite);
        }
        else
        {
            scroller.addChildAt(sprite, appearance.Layer);
        }
        native = sprite;
        return true;
    }

    internal static SpriteLib? FindCachedAtlas(String key, bool markUsed = false)
    {
        if (Assets.Class.lib.cache.get(key) is not HaxeProxyBase entry)
        {
            return null;
        }
        var cached = entry.ToVirtual<virtual_lib_used_>();
        var library = cached.lib;
        var libraryIsMissingOrIsDestroyed = library == null || library.isDestroyed();
        if (libraryIsMissingOrIsDestroyed)
        {
            return null;
        }

        if (markUsed)
        {
            cached.used = true;
        }
        return library;
    }

    public void OnCreated(EntitySpawn spawn, HaxeProxyBase native)
    {
        if (this.sprites.TryGetValue(spawn.NetId, out var previous))
        {
            this.RemoveSprite(spawn.NetId, previous);
        }
        this.sprites.Add(spawn.NetId, new Visual((HSprite)native));
    }

    public void OnWorldFrame(WorldFrame frame, Func<uint, bool> tryRecreate)
    {
        this.frameTimeMs = frame.ServerTimeMs;
        foreach (var state in frame.Entities)
        {
            if (state?.Kind != this.Kind || !this.sprites.TryGetValue(state.NetId, out var visual))
            {
                continue;
            }
            if (visual.Sprite.destroyed)
            {
                tryRecreate(state.NetId);
            }
            else
            {
                var firstFrameMsIsNegative = visual.FirstFrameMs < 0;
                if (firstFrameMsIsNegative)
                {
                    visual.FirstFrameMs = this.frameTimeMs;
                }
            }
        }
    }

    public void Tick(long nowMs)
    {
        var nowSec = nowMs / 1000.0;
        foreach (var (id, visual) in this.sprites)
        {
            var nowMsAtLeastRemoveAtMs = nowMs >= visual.RemoveAtMs;
            if (nowMsAtLeastRemoveAtMs)
            {
                this.RemoveSprite(id, visual);
                continue;
            }
            if (visual.Sprite.destroyed || nowMs < visual.FirstFrameMs + SnapshotTiming.INTERPOLATION_DELAY_MS
                || !history.TryGetEntityBracket(id, nowSec,
                    out var previous, out var next, out var ratio, out var renderTime)
                || previous.CombatVisual == null || next.CombatVisual == null)
            {
                continue;
            }

            var a = previous.CombatVisual;
            var b = next.CombatVisual;
            var style = ratio < 0.5 ? a : b;
            var sprite = visual.Sprite;
            ApplyStyle(visual, style);
            sprite.x = double.Lerp(a.X, b.X, ratio);
            sprite.y = double.Lerp(a.Y, b.Y, ratio);
            sprite.rotation = a.Rotation + (System.Math.IEEERemainder(b.Rotation - a.Rotation, System.Math.Tau) * ratio);
            sprite.scaleX = style.ScaleX;
            sprite.scaleY = style.ScaleY;
            sprite.alpha = double.Lerp(a.Alpha, b.Alpha, ratio);
            sprite.set_visible(style.Visible);
            visual.Animation.SyncAnimation(sprite, previous.Animation, next.Animation, renderTime);
        }
    }

    public void Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason)
    {
        if (this.sprites.TryGetValue(netId, out var visual) && ReferenceEquals(visual.Sprite, native))
        {
            var notDestroyedAndReasonMatchesRange = !visual.Sprite.destroyed && reason is EntityDespawnReason.Removed or EntityDespawnReason.Reconciled;
            if (notDestroyedAndReasonMatchesRange)
            {
                visual.RemoveAtMs = this.frameTimeMs + SnapshotTiming.INTERPOLATION_DELAY_MS;
            }
            else
            {
                this.RemoveSprite(netId, visual);
            }
            return;
        }
        if (native is HSprite sprite && !sprite.destroyed)
        {
            sprite.remove();
        }
    }

    public void OnEpochReset()
    {
        foreach (var (id, visual) in this.sprites)
        {
            this.RemoveSprite(id, visual);
        }
        this.frameTimeMs = 0;
    }

    private void RemoveSprite(uint id, Visual visual)
    {
        this.sprites.Remove(id);
        visual.Animation.Reset();
        if (!visual.Sprite.destroyed)
        {
            visual.Sprite.remove();
        }
    }

    private static void ApplyStyle(Visual visual, HeroCombatVisualState style)
    {
        var sprite = visual.Sprite;
        var previous = visual.Style;
        var previousBlendDiffersFromBlend = previous?.Blend != style.Blend;
        if (previousBlendDiffersFromBlend)
        {
            sprite.blendMode = style.Blend switch
            {
                HeroEffectBlend.Add => new BlendMode.Add(),
                HeroEffectBlend.AlphaAdd => new BlendMode.AlphaAdd(),
                HeroEffectBlend.SoftAdd => new BlendMode.SoftAdd(),
                _ => new BlendMode.Alpha(),
            };
        }
        var color = previous?.Tint != style.Tint ? sprite.color : null;
        if (color != null)
        {
            color.x = ((style.Tint >> 16) & 0xFF) / 255.0;
            color.y = ((style.Tint >> 8) & 0xFF) / 255.0;
            color.z = (style.Tint & 0xFF) / 255.0;
        }
        var didSpritePivotChange = previous?.PivotMode != style.PivotMode || previous.PivotX != style.PivotX || previous.PivotY != style.PivotY;
        if (didSpritePivotChange)
        {
            var pivot = sprite.pivot ?? new SpritePivot();
            pivot.isUndefined = style.PivotMode == HeroEffectPivotMode.AtlasDefault;
            pivot.usingFactor = style.PivotMode == HeroEffectPivotMode.Ratio;
            if (pivot.usingFactor)
            {
                pivot.centerFactorX = style.PivotX;
                pivot.centerFactorY = style.PivotY;
            }
            else
            {
                pivot.coordX = style.PivotX;
                pivot.coordY = style.PivotY;
            }
            sprite.pivot = pivot;
            sprite.setFrame(sprite.frame);
        }
        visual.Style = style;
    }

    private static bool TryReadSpawn(EntitySpawn spawn, [NotNullWhen(true)] out HeroCombatVisualSpawn? appearance)
    {
        appearance = null;
        if (spawn.EntityData is not { Length: > 0 and <= 2048 } data)
        {
            return false;
        }

        try
        {
            appearance = MessagePackSerializer.Deserialize<HeroCombatVisualSpawn>(data);
        }
        catch (MessagePackSerializationException)
        {
            return false;
        }
        return appearance?.OwnerGuid is { Length: > 0 } && appearance.ParentNetId != spawn.NetId && HeroCombatVisualSample.IsValidSprite(
            appearance.Atlas, appearance.Group, appearance.Frame, appearance.Layer);
    }
}
