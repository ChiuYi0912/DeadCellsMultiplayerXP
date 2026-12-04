namespace DeadCellsMultiplayerX.Client.World.Entities;

using System.Diagnostics.CodeAnalysis;
using dc;
using dc.libs.heaps.slib;
using DeadCellsMultiplayerX.Client.Session.Guest;
using DeadCellsMultiplayerX.Client.World.Frames;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.Snapshots;
using DeadCellsMultiplayerX.Engine.Adapters.Animation;
using DeadCellsMultiplayerX.Engine.Utilities;
using HaxeProxy.Runtime;
using MessagePack;
using ModCore.Utilities;

internal sealed class ClientHeroCombatVisuals(string localGuid, WorldFrameHistory history) : IClientEntityKindHandler
{
    private readonly Dictionary<uint, (HSprite Sprite, SpriteAnimationPlayer Animation)> sprites = [];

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

        var level = LevelUtils.ResolveLevel(GuestGameSession.Game, spawn.LevelId, spawn.SubLevelIndex);
        var scroller = level?.scroller;
        var library = Assets.Class.lib.get(appearance.Atlas.AsHaxeString());
        var group = appearance.Group.AsHaxeString();
        if (scroller is null || library == null || library.groups.get(group) == null)
        {
            return false;
        }

        var sprite = new HSprite(library, group, Ref<int>.In(appearance.Frame), null);
        sprite.set_visible(false);
        scroller!.addChildAt(sprite, appearance.Layer);
        native = sprite;
        return true;
    }

    public void OnCreated(EntitySpawn spawn, HaxeProxyBase native)
        => this.sprites.Add(spawn.NetId, ((HSprite)native, new SpriteAnimationPlayer()));

    public void Tick(long nowMs)
    {
        var nowSec = nowMs / 1000.0;
        foreach (var (id, visual) in this.sprites)
        {
            if (visual.Sprite.destroyed || !history.TryGetEntityBracket(id, nowSec,
                    out var previous, out var next, out var ratio, out var renderTime)
                || previous.CombatVisual == null || next.CombatVisual == null)
            {
                continue;
            }

            var a = previous.CombatVisual;
            var b = next.CombatVisual;
            var sprite = visual.Sprite;
            sprite.x = double.Lerp(a.X, b.X, ratio);
            sprite.y = double.Lerp(a.Y, b.Y, ratio);
            sprite.rotation = a.Rotation + (System.Math.IEEERemainder(b.Rotation - a.Rotation, System.Math.Tau) * ratio);
            sprite.scaleX = ratio < 0.5 ? a.ScaleX : b.ScaleX;
            sprite.scaleY = ratio < 0.5 ? a.ScaleY : b.ScaleY;
            sprite.alpha = double.Lerp(a.Alpha, b.Alpha, ratio);
            sprite.set_visible(ratio < 0.5 ? a.Visible : b.Visible);
            visual.Animation.SyncAnimation(sprite, previous.Animation, next.Animation, renderTime);
        }
    }

    public void Despawn(uint netId, HaxeProxyBase? native, EntityDespawnReason reason)
    {
        if (this.sprites.Remove(netId, out var visual))
        {
            visual.Animation.Reset();
        }
        if (native is HSprite sprite && !sprite.destroyed)
        {
            sprite.remove();
        }
    }

    private static bool TryReadSpawn(EntitySpawn spawn, [NotNullWhen(true)] out HeroCombatVisualSpawn? appearance)
    {
        appearance = null;
        if (spawn.EntityData.Length is 0 or > 2048)
        {
            return false;
        }

        try
        {
            appearance = MessagePackSerializer.Deserialize<HeroCombatVisualSpawn>(spawn.EntityData);
        }
        catch (MessagePackSerializationException)
        {
            return false;
        }
        return appearance != null && !string.IsNullOrEmpty(appearance.Atlas) && !string.IsNullOrEmpty(appearance.Group)
            && appearance.Frame >= 0;
    }
}
