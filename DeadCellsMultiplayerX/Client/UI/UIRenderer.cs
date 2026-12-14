namespace DeadCellsMultiplayerX.Client.UI;

using dc;
using dc.h3d;
using dc.h3d.mat;
using dc.hxd;
using dc.libs.heaps.slib;
using dc.shader;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using ModCore.Utilities;

public static class UIRenderer
{
    public static HSprite CreateHeroSpr(string skinMould, dc.h2d.Object parent)
    {
        var idle = "idle".AsHaxeString();
        var skinInfo = Cdb.Class.getSkinInfo(skinMould.AsHaxeString())
            .ToVirtual<virtual_colorMap_consoleCmdId_glowData_group_head_incompatibleHeads_item_model_onlyDefaultHead_scarfBlendMode_scarfs_>();
        var lib = Assets.Class.getHeroLib(Cdb.Class.getSkinInfo(skinMould.AsHaxeString()));

        var spr = new HSprite(lib, idle, Ref<int>.Null, null);
        spr.get_anim().play(idle, null, null)?.loop(null).genSpeed = 0.4;
        spr.set_visible(true);
        parent.addChild(spr);

        Res.Class.load("atlas/beheaded_aladdin_s.png".AsHaxeString())
            .toTexture().set_filter(new Filter.Nearest());

        // Shader 管线
        var colorMap = new ColorMap(Assets.Class.getHeroColorMap(skinInfo));
        var normalMap = new NormalMap(lib.getNormalMapFromSprite(spr));
        var dirLight = new DirLighted();

        spr.addShader(colorMap);
        spr.addShader(normalMap);
        spr.addShader(dirLight);

        // 全局光照
        SetDefaultDirectionalLighting(spr, dirLight);

        return spr;
    }

    private static void SetDefaultDirectionalLighting(HSprite spr, DirLighted light)
    {
        var globals = spr.getScene().ctx.manager.globals;
        var g = light.shader.globals;

        int shadowId = -1, dirId = -1;
        for (var i = 0; i < g.length; i++)
        {
            var c = g.getDyn(i);
            var name = c.v.name.ToString();
            var parent = c.v.parent.name.ToString();
            var parentDiffersFromLight = parent != "light";
            if (parentDiffersFromLight)
            {
                continue;
            }

            var nameMatchesShadowColor = name == "shadowColor";
            if (nameMatchesShadowColor)
            {
                shadowId = c.globalId;
            }

            var nameMatchesDirVec = name == "dirVec";
            if (nameMatchesDirVec)
            {
                dirId = c.globalId;
            }

            var shadowIdDiffersFrom1AndDirIdDiffersFrom1 = shadowId != -1 && dirId != -1;
            if (shadowIdDiffersFrom1AndDirIdDiffersFrom1)
            {
                break;
            }
        }

        var shadowIdDiffersFrom1Now = shadowId != -1;
        if (shadowIdDiffersFrom1Now)
        {
            globals.map.set(shadowId, new Vector(Ref<double>.In(1), Ref<double>.In(1), Ref<double>.In(1), Ref<double>.In(1)));
        }

        var dirIdDiffersFrom1Now = dirId != -1;
        if (dirIdDiffersFrom1Now)
        {
            globals.map.set(dirId, new Vector(Ref<double>.In(0), Ref<double>.In(0), Ref<double>.In(1), Ref<double>.In(1)));
        }
    }
}
