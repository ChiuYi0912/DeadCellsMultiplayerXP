namespace DeadCellsMultiplayerX.Gameplay.Serialization;

using System.Buffers;
using System.Runtime.CompilerServices;
using dc.haxe.io;
using dc.hxbit;
using Hashlink.Virtuals;
using HaxeProxy.Runtime;
using HaxeProxy.Runtime.Internals;
using MessagePack;
using MessagePack.Formatters;

public sealed class HxbitMessagePackFormatter<T> : IMessagePackFormatter<T?>
    where T : HaxeObject
{
    private static readonly ThreadLocal<Serializer> SerializerPool = new(() => new Serializer());

    private readonly dc.hl.Class? knownClass;
    private readonly int knownClassId;

    public HxbitMessagePackFormatter() { }

    public HxbitMessagePackFormatter(dc.hl.Class hxClass, int clid)
    {
        this.knownClass = hxClass;
        this.knownClassId = clid;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
    {
        var binSeq = reader.ReadBytes();
        if (binSeq == null)
        {
            return default;
        }

        var ser = SerializerPool.Value!;
        var span = binSeq.Value.IsSingleSegment ? binSeq.Value.FirstSpan : binSeq.Value.ToArray().AsSpan();
        unsafe
        {
            fixed (byte* p = span)
            {
                var bytes = new Bytes((IntPtr)p, span.Length);
                try
                {
                    ser.beginLoad(bytes, default);
                    var hasKnownClass = this.knownClass != null;
                    if (hasKnownClass)
                    {
                        return (T?)ser.getRef(this.knownClass, this.knownClassId);
                    }

                    var value = ser.getAnyRef();
                    return value == null ? null : HaxeProxyHelper.ToObject<T>(value);
                }
                finally
                {
                    ser.endLoad();
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Serialize(ref MessagePackWriter writer, T? value, MessagePackSerializerOptions options)
    {
        if (value == null)
        {
            writer.WriteNil();
            return;
        }

        var ser = SerializerPool.Value!;
        ser.beginSave();
        var reference = value.ToVirtual<virtual___uid_getCLID_getSerializeSchema_serialize_unserialize_unserializeInit_>();
        var knownClassIsMissing = this.knownClass == null;
        if (knownClassIsMissing)
        {
            ser.addAnyRef(reference);
        }
        else
        {
            ser.addKnownRef(reference);
        }

        var data = ser.endSave(default);

        unsafe
        {
            var span = new ReadOnlySpan<byte>((void*)data.b, data.length);
            writer.Write(span);
        }
    }
}
