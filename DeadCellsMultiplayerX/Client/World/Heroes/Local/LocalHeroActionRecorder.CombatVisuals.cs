namespace DeadCellsMultiplayerX.Client.World.Heroes.Local;

using System.Runtime.CompilerServices;
using dc;
using dc.en;
using dc.en.active;
using dc.hl.types;
using dc.libs.heaps.slib;
using DeadCellsMultiplayerX.Client.World.Entities;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Animation;

internal sealed partial class LocalHeroActionRecorder
{
    private readonly HashSet<Entity> combatVisuals = [];
    private readonly ConditionalWeakTable<HSprite, CombatSpriteId> combatSpriteIds = [];
    private readonly Dictionary<SpriteLib, String> combatAtlases = [];
    private uint lastCombatVisualId;

    private sealed record CombatSpriteId(uint Value);

    private void TrackCombatVisual(Entity entity)
    {
        if (this.combatVisuals.Count < HeroCombatVisualSample.MaxPerHero)
        {
            this.combatVisuals.Add(entity);
        }
    }

    internal List<HeroCombatVisualSample>? CaptureCombatVisuals(Hero hero, LevelKey level,
        NativeAnimationCapture animations, long nowMs)
    {
        if (!this.CanRecord(hero))
        {
            return null;
        }

        List<HeroCombatVisualSample>? samples = null;
        foreach (var entity in this.combatVisuals.ToArray())
        {
            if (entity.destroyed || !ReferenceEquals(entity._level, hero._level))
            {
                this.combatVisuals.Remove(entity);
                continue;
            }

            CaptureSprite(entity.spr, entity.curLayer);
            switch (entity)
            {
                case StandardTurret turret:
                    CaptureSprite(turret.bow, Const.Class.DP_ROOM_MAIN);
                    CaptureSprites(turret.saws, Const.Class.DP_ROOM_MAIN);
                    break;
                case HeavyTurret turret:
                    CaptureSprite(turret.bow0, Const.Class.DP_ROOM_MAIN);
                    CaptureSprite(turret.bow1, Const.Class.DP_ROOM_MAIN);
                    break;
                case HorizontalTurret turret:
                    CaptureSprite(turret.bow0, Const.Class.DP_ROOM_MAIN);
                    CaptureSprite(turret.bow1, Const.Class.DP_ROOM_MAIN);
                    break;
                case Cannon cannon:
                    CaptureSprite(cannon.leftCannon, Const.Class.DP_ROOM_MAIN_BACK);
                    CaptureSprite(cannon.rightCannon, Const.Class.DP_ROOM_MAIN_BACK);
                    break;
                case GroundSaw trap:
                    CaptureSprites(trap.sawSprites, Const.Class.DP_ROOM_MAIN);
                    break;
            }
        }
        return samples;

        void CaptureSprites(ArrayObj? sprites, int layer)
        {
            if (sprites == null)
            {
                return;
            }
            for (var i = 0; i < sprites.length && samples?.Count != HeroCombatVisualSample.MaxPerHero; i++)
            {
                CaptureSprite(sprites.getDyn(i) as HSprite, layer);
            }
        }

        void CaptureSprite(HSprite? sprite, int layer)
        {
            if (samples?.Count == HeroCombatVisualSample.MaxPerHero || sprite == null
                || sprite.destroyed || sprite.lib == null || sprite.parent == null)
            {
                return;
            }
            var atlas = this.FindCombatAtlas(sprite.lib);
            var group = sprite.groupName?.ToString();
            var frame = sprite.frame;
            if (atlas == null || group == null || !HeroCombatVisualSample.IsValidSprite(atlas, group, frame, layer))
            {
                return;
            }

            var (pivotMode, pivotX, pivotY) = CapturePivot(sprite.pivot);
            var color = sprite.color;
            var state = new HeroCombatVisualState(sprite.x, sprite.y, sprite.rotation, sprite.scaleX, sprite.scaleY,
                sprite.alpha, sprite.visible, pivotMode, pivotX, pivotY, CaptureBlend(sprite.blendMode),
                color == null ? 0xFFFFFF : PackColor(color.x, color.y, color.z));
            if (state.IsValid())
            {
                var id = this.combatSpriteIds.GetValue(sprite, _ => new CombatSpriteId(++this.lastCombatVisualId));
                (samples ??= []).Add(new(id.Value, atlas, group, frame, layer, state,
                    animations.Capture(sprite, level, nowMs)));
            }
        }
    }

    private string? FindCombatAtlas(SpriteLib library)
    {
        var assets = Assets.Class;
        var builtIn = library switch
        {
            _ when library == assets.gameElements => ClientHeroCombatVisuals.GameElementsAtlas,
            _ when library == assets.fx => ClientHeroCombatVisuals.CommonFxAtlas,
            _ when library == assets.fxWeapon => ClientHeroCombatVisuals.WeaponFxAtlas,
            _ when library == assets.fxEnemy => ClientHeroCombatVisuals.EnemyFxAtlas,
            _ when library == assets.fxDisplace => ClientHeroCombatVisuals.DisplaceFxAtlas,
            _ => null,
        };
        if (builtIn != null)
        {
            return builtIn;
        }

        if (this.combatAtlases.TryGetValue(library, out var cached) && ClientHeroCombatVisuals.FindCachedAtlas(cached) == library)
        {
            return cached.ToString();
        }

        var keys = assets.lib.cache.keys();
        while (keys.hasNext.Invoke())
        {
            var key = keys.next.Invoke();
            if (ClientHeroCombatVisuals.FindCachedAtlas(key) == library)
            {
                this.combatAtlases[library] = key;
                return key.ToString();
            }
        }
        return null;
    }
}
