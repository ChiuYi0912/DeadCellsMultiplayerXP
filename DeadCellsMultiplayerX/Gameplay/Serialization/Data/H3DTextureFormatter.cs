namespace DeadCellsMultiplayerX.Gameplay.Serialization.Data;

using CoreLibrary.Core.Extensions;
using dc.h3d.mat;
using dc.hl.types;
using MessagePack;
using MessagePack.Formatters;

public class H3DTextureFormatter : IMessagePackFormatter<Texture?>
{
    private static readonly dc.hxd.PixelFormat[] FormatLookup =
    [
        new dc.hxd.PixelFormat.ARGB(),
        new dc.hxd.PixelFormat.BGRA(),
        new dc.hxd.PixelFormat.RGBA(),
        new dc.hxd.PixelFormat.RGBA16F(),
        new dc.hxd.PixelFormat.RGBA32F(),
        new dc.hxd.PixelFormat.R8(),
        new dc.hxd.PixelFormat.R16F(),
        new dc.hxd.PixelFormat.R32F(),
        new dc.hxd.PixelFormat.RG8(),
        new dc.hxd.PixelFormat.RG16F(),
        new dc.hxd.PixelFormat.RG32F(),
        new dc.hxd.PixelFormat.RGB8(),
        new dc.hxd.PixelFormat.RGB16F(),
        new dc.hxd.PixelFormat.RGB32F(),
        new dc.hxd.PixelFormat.SRGB(),
        new dc.hxd.PixelFormat.SRGB_ALPHA(),
        new dc.hxd.PixelFormat.RGB10A2(),
        new dc.hxd.PixelFormat.RG11B10UF()
    ];

    private static readonly TextureFlags[] FlagLookup =
    [
        new TextureFlags.Target(),
        new TextureFlags.Cube(),
        new TextureFlags.MipMapped(),
        new TextureFlags.ManualMipMapGen(),
        new TextureFlags.IsNPOT(),
        new TextureFlags.NoAlloc(),
        new TextureFlags.Dynamic(),
        new TextureFlags.AlphaPremultiplied(),
        new TextureFlags.WasCleared(),
        new TextureFlags.Loading(),
        new TextureFlags.Serialize(),
        new TextureFlags.IsArray()
    ];

    public Texture? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
    {
        if (reader.TryReadNil())
        {
            return null;
        }

        var readArrayHeaderDiffersFrom4 = reader.ReadArrayHeader() != 4;
        if (readArrayHeaderDiffersFrom4)
        {
            throw new MessagePackSerializationException("Invalid texture descriptor.");
        }

        var width = reader.ReadInt32();
        var height = reader.ReadInt32();
        var formatIndex = reader.ReadInt32();
        var flagsInt = reader.ReadInt32();


        var cannotDeserialize = (uint)formatIndex >= FormatLookup.Length || width <= 0 || height <= 0;
        if (cannotDeserialize)
        {
            throw new MessagePackSerializationException("Invalid texture format or dimensions.");
        }
        var format = FormatLookup[formatIndex];
        var flagsArray = FlagsIntToArray(flagsInt);
        return new Texture(width, height, flagsArray, format, null);
    }

    public void Serialize(ref MessagePackWriter writer, Texture? value, MessagePackSerializerOptions options)
    {
        if (value == null)
        { writer.WriteNil(); return; }

        writer.WriteArrayHeader(4);
        writer.Write(value.width);
        writer.Write(value.height);
        writer.Write(checked((byte)value.format.RawIndex));
        writer.Write(value.flags);
    }
    private static ArrayObj FlagsIntToArray(int flags)
    {
        var list = new List<TextureFlags>();
        for (var i = 0; i < FlagLookup.Length; i++)
        {
            var flagsIsNonzero = (flags & (1 << i)) != 0;
            if (flagsIsNonzero)
            {
                list.Add(FlagLookup[i]);
            }
        }
        return list.ToArrayObj();
    }

}
