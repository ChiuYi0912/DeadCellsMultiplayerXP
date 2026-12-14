namespace DeadCellsMultiplayerX.Bytecode;

using HashlinkNET.Bytecode;
using HashlinkNET.Bytecode.Editing;

/// <summary>Process-wide Worker policies. Never install these in a playable client.</summary>
internal static class ServerBytecode
{
    // DCCM 35.17.1 HLB v4, OpenGL Steam and GOG. Function indices differ by store.
    internal static void Rewrite(HlCode code)
    {
        var isUnsupportedBytecodeVersion = code.Version != 4;
        if (isUnsupportedBytecodeVersion)
        {
            throw new NotSupportedException($"Unsupported HLB version {code.Version}.");
        }

        var visibility = Resolve(code, "Entity", "_isOnScreen",
            "4XTTQxecakIQSQJkoBb3uPkNGN6AEBoxpsDXOEX6/n8=", "As25VrT2bN/4qTU3Rz1lZM2zv9jATiX3ND4ZbTplAhw=");
        var fullscreen = Resolve(code, "hxd.Window", "setFullScreen",
            "vdNw7DSkkh4F6Ii5Tgu5BCqEn1YLwPvScRaKiKaMuQE=", "dcIVNA4N7Dzi5tx2j2C4Lp5Bus9ZOFl4QX+30do3SKI=");

        // These edits only use existing registers and immediates. Stage both bodies before publishing either.
        var visible = EditCopy(visibility);
        var window = EditCopy(fullscreen);
        var hasUnexpectedMethodSignature = visible.ArgumentCount != 1 || visible.ReturnType.Value.Kind != HlTypeKind.Bool
            || window.ArgumentCount != 2 || window.Arguments[1].Value.Kind != HlTypeKind.Bool
            || window.ReturnType.Value.Kind != HlTypeKind.Void;
        if (hasUnexpectedMethodSignature)
        {
            throw new InvalidDataException("Unexpected Worker method signature.");
        }

        var result = visible.Instructions[^1].Operands[0];
        visible.Instructions.Clear();
        visible.Instructions.Add(new(HlOpcodeKind.Bool, result, HlOperand.Immediate(1)));
        visible.Instructions.Add(new(HlOpcodeKind.Ret, result));
        visible.Apply();

        var exit = window.Instructions[^1];
        window.Instructions.Clear();
        window.Instructions.Add(exit);
        window.Apply();

        Publish(visibility, visible.Function);
        Publish(fullscreen, window.Function);
    }

    private static HlFunction Resolve(HlCode code, string owner, string method, string steam, string gog)
    {
        if (code.FindType(owner) is not HlTypeWithObj type
            || type.Obj.Protos.SingleOrDefault(p => p.Name == method) is not { } proto
            || code.GetFunctionById(proto.FIndex) is not { } function)
        {
            throw new InvalidDataException($"Missing native method {owner}.{method}.");
        }

        var hasInvalidReceiverRegister = function.LocalVariables.Length == 0 || function.LocalVariables[0].Value != type;
        if (hasInvalidReceiverRegister)
        {
            throw new InvalidDataException($"Missing native method {owner}.{method}.");
        }

        var hash = function.ComputeOpcodesHash();
        var hasUnknownOpcodes = hash != steam && hash != gog;
        if (hasUnknownOpcodes)
        {
            throw new InvalidDataException($"Unrecognized or already modified {owner}.{method} ({hash}).");
        }
        return function;
    }

    private static HlFunctionPatcher EditCopy(HlFunction source)
        => new(new HlFunction(source.FunctionIndex, source.Type, source.LocalVariables, source.Opcodes, source.Name)
        {
            Debug = source.Debug,
        });

    private static void Publish(HlFunction destination, HlFunction edited)
    {
        destination.Opcodes = edited.Opcodes;
        destination.Debug = edited.Debug;
        destination.Assigns = edited.Assigns;
    }
}
