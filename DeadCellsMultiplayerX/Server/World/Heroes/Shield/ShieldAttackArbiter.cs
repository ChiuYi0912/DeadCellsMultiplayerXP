namespace DeadCellsMultiplayerX.Server.World.Heroes.Shield;

using dc.en;
using dc.tool.atk;
using dc.tool.weap;
using DeadCellsMultiplayerX.Contracts.Actions;
using DeadCellsMultiplayerX.Contracts.HeroMessages;
using DeadCellsMultiplayerX.Engine.Utilities;
using DeadCellsMultiplayerX.Server.World.Heroes;
using DeadCellsMultiplayerX.Server.World.Replication.Entities;
using Serilog;

internal sealed class ShieldAttackArbiter(
    ServerActorState actorState,
    ServerEntityRegistry entities,
    Func<long> clock)
{
    private static readonly ILogger Logger =
        Log.ForContext("SourceContext", "ShieldAttackArbiter");

    private readonly Dictionary<BaseShield, PendingBlock> pendingBlocks =
        [with(ReferenceEqualityComparer.Instance)];


    private sealed record PendingBlock(string Guid, ShieldBlockData Data);

    public void OnBlock(
        ServerHero hero,
        BaseShield shield,
        AttackData? sourceAtk,
        bool fullParry)
    {
        if (hero == null || !hero.IsAlive || shield == null || shield.destroyed)
        {
            return;
        }

        var now = clock();
        var blockKind = fullParry
            ? ShieldBlockKind.Full
            : ShieldBlockKind.Partial;

        var sourceMob = sourceAtk?.source as Mob;
        var sourceNetId = sourceMob != null
            && entities.TryGetNetId(sourceMob, out var netId)
                ? netId
                : 0u;

        var skillInterrupted = false;

        if (fullParry
            && sourceMob != null
            && !sourceMob.destroyed
            && sourceAtk != null
            && sourceAtk.carrier == null
            && !sourceAtk.hasTag(14)
            && !sourceAtk.hasTag(18)
            && !sourceAtk.hasTag(22)
            && !sourceAtk.hasTag(29))
        {
            skillInterrupted = sourceMob.hasSkillCharging();
            sourceMob.interruptSkills();
        }

        var skillInfo = shield.get_curSkillInf();
        var stunSeconds = skillInfo?.props?.duration ?? 0.0;
        var stunMs = (long)Math.Max(0, stunSeconds * 1000.0);

        var data = new ShieldBlockData
        {
            Slot = shield.item?.posID ?? 0,
            BlockKind = blockKind,
            Held = blockKind == ShieldBlockKind.Partial,
            SourceNetId = sourceNetId,
            StunDurationMs = stunMs,
            SkillInterrupted = skillInterrupted,
            ParryWindowEndMs = now + (long)Math.Max(0, shield.totalParryDurationS * 1000.0),
        };
        var message = new HeroEventMessage
        {
            Epoch = actorState.Epoch,
            EventId = actorState.NextEventId(),
            CasterGuid = hero.OwnerGuid,
            ServerTimeMs = now,
            LevelId = hero.Level?.map?.id?.ToString() ?? string.Empty,
            SubLevelIndex = hero.Level is { } level ? level.GetSubLevelIndex() : -1,
        };
        this.pendingBlocks[shield] = new PendingBlock(hero.OwnerGuid, data);
        actorState.RecordBlock(message, data);

        Logger.Information(
            "Shield block: guid={Guid} kind={Kind} source={Source} " +
            "stunMs={StunMs} interrupted={Interrupted}",
            hero.OwnerGuid, blockKind, sourceNetId, stunMs, skillInterrupted);
    }

    public void OnCounter(
        BaseShield shield,
        AttackData? sourceAtk,
        bool fullParry)
    {
        if (shield == null)
        {
            return;
        }

        if (this.pendingBlocks.Remove(shield, out var outcome))
        {
            outcome.Data.Countered = true;
            Logger.Information(
                "Shield counter: guid={Guid} fullParry={FullParry} source={Source}",
                outcome.Guid, fullParry, sourceAtk?.source);
        }
    }

    public void Clear() => this.pendingBlocks.Clear();
}
