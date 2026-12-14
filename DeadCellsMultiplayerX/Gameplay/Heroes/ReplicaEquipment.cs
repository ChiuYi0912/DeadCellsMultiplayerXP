namespace DeadCellsMultiplayerX.Gameplay.Heroes;

using dc;
using dc.en;
using dc.tool;
using dc.tool.hero;
using DeadCellsMultiplayerX.Engine;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal sealed class ReplicaEquipment(Func<Hero, bool> isReplica)
{
    public void RegisterHooks(HookGroup hooks)
    {
        hooks.Subscribe(() => Hook_HeroWeaponsManager.updateWeapons += this.Hook_HeroWeaponsManager_updateWeapons,
            () => Hook_HeroWeaponsManager.updateWeapons -= this.Hook_HeroWeaponsManager_updateWeapons);
        hooks.Subscribe(() => Hook_HeroActiveSkillsManager.updateSkills += this.Hook_HeroActiveSkillsManager_updateSkills,
            () => Hook_HeroActiveSkillsManager.updateSkills -= this.Hook_HeroActiveSkillsManager_updateSkills);
        hooks.Subscribe(() => Hook_HeroActiveSkillsManager.onEquippedItemsUpdated += this.Hook_HeroActiveSkillsManager_onEquippedItemsUpdated,
            () => Hook_HeroActiveSkillsManager.onEquippedItemsUpdated -= this.Hook_HeroActiveSkillsManager_onEquippedItemsUpdated);
        hooks.Subscribe(() => Hook_HeroWeaponsManager.applyHudLockFade += this.Hook_HeroWeaponsManager_applyHudLockFade,
            () => Hook_HeroWeaponsManager.applyHudLockFade -= this.Hook_HeroWeaponsManager_applyHudLockFade);
        hooks.Subscribe(() => Hook_HeroActiveSkillsManager.hudGetSkillPower += this.Hook_HeroActiveSkillsManager_hudGetSkillPower,
            () => Hook_HeroActiveSkillsManager.hudGetSkillPower -= this.Hook_HeroActiveSkillsManager_hudGetSkillPower);
        hooks.Subscribe(() => Hook_Weapon.get_hudSkill += this.Hook_Weapon_get_hudSkill,
            () => Hook_Weapon.get_hudSkill -= this.Hook_Weapon_get_hudSkill);
        hooks.Subscribe(() => Hook_Hero.onEquipedItemsChange += this.Hook_Hero_onEquipedItemsChange,
            () => Hook_Hero.onEquipedItemsChange -= this.Hook_Hero_onEquipedItemsChange);
    }

    private void Hook_HeroWeaponsManager_updateWeapons(Hook_HeroWeaponsManager.orig_updateWeapons orig, HeroWeaponsManager self)
    {
        if (!isReplica(self.hero))
        {
            orig(self);
        }
    }

    private void Hook_HeroActiveSkillsManager_updateSkills(Hook_HeroActiveSkillsManager.orig_updateSkills orig,
        HeroActiveSkillsManager self)
    {
        if (!isReplica(self.hero))
        {
            orig(self);
        }
    }

    private void Hook_HeroWeaponsManager_applyHudLockFade(Hook_HeroWeaponsManager.orig_applyHudLockFade orig,
        HeroWeaponsManager self)
    {
        if (!isReplica(self.hero))
        {
            orig(self);
        }
    }

    private void Hook_HeroActiveSkillsManager_onEquippedItemsUpdated(
        Hook_HeroActiveSkillsManager.orig_onEquippedItemsUpdated orig, HeroActiveSkillsManager self,
        bool duringHeroInit, bool duringItemTransform)
    {
        if (!isReplica(self.hero))
        {
            orig(self, duringHeroInit, duringItemTransform);
            return;
        }

        var isOutsideEquipmentSetup = !duringHeroInit && !duringItemTransform;
        if (isOutsideEquipmentSetup)
        {
            self.killEntities();
        }

        var inventory = self.hero.inventory;
        for (var slot = 0; slot < self.activeSkills.length; slot++)
        {
            var item = inventory.getActiveOn(slot);
            if (item == null)
            {
                continue;
            }

            var skill = HashlinkValues.ToObject<HeroActiveSkill>(self.activeSkills.getDyn(slot))
                ?? throw new InvalidOperationException($"Replica active skill slot {slot} is not initialized.");
            skill.useActiveItem(item);
            if (!duringItemTransform)
            {
                item.removeAllAffixes("ShopRerolled".AsHaxeString());
            }
        }

        self.restoreItemCooldowns();


        var powers = self.passivePowers;
        var reordered = new PassivePower?[powers.length];
        for (var slot = 0; slot < powers.length; slot++)
        {
            var power = HashlinkValues.ToObject<PassivePower>(powers.getDyn(slot));
            if (power == null)
            {
                continue;
            }

            var position = power.item.posID;
            var positionIsNegative = position < 0;
            if (positionIsNegative)
            {
                power.kill(false);
                continue;
            }

            var positionAtLeastReorderedLength = position >= reordered.Length;
            if (positionAtLeastReorderedLength)
            {
                Array.Resize(ref reordered, position + 1);
            }
            reordered[position] = power;
        }

        for (var slot = 0; slot < powers.length; slot++)
        {
            var power = reordered[slot];
            var item = inventory.getActiveOn(slot);
            var shouldRemoveAllAffixes = power == null && item != null && item.hasTag("PassivePower".AsHaxeString());
            if (shouldRemoveAllAffixes)
            {
                power = _PassivePower.s_create(self.hero, item);
                power.item.removeAllAffixes("ShopRerolled".AsHaxeString());
            }
            powers.array[slot] = power;
        }
    }

    private dc.ui.hud.Skill? Hook_HeroActiveSkillsManager_hudGetSkillPower(
        Hook_HeroActiveSkillsManager.orig_hudGetSkillPower orig, HeroActiveSkillsManager self, int slot)
        => isReplica(self.hero) ? null : orig(self, slot);

    private dc.ui.hud.Skill? Hook_Weapon_get_hudSkill(Hook_Weapon.orig_get_hudSkill orig, Weapon weapon)
        => isReplica(weapon.owner) ? null : orig(weapon);

    private void Hook_Hero_onEquipedItemsChange(Hook_Hero.orig_onEquipedItemsChange orig, Hero hero,
        Ref<bool> updateHUD, Ref<bool> duringHeroInit, Ref<bool> duringItemTransform)
        => orig(hero, isReplica(hero) ? Ref<bool>.In(false) : updateHUD, duringHeroInit, duringItemTransform);
}
