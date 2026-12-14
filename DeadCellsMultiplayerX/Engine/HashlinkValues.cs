namespace DeadCellsMultiplayerX.Engine;

using Hashlink.Proxy;
using HaxeProxy.Runtime;

internal static class HashlinkValues
{
    public static T? ToObject<T>(object? value) where T : HaxeObject
    {
        if (value is T typed)
        {
            return typed;
        }

        if (value is HashlinkObj obj)
        {
            try
            {
                return obj.AsHaxe<T>();
            }
            catch (Exception ex) when (
                ex is InvalidCastException or NotSupportedException or InvalidOperationException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// 把数组中的原始 HashlinkObject 转成强类型 Virtual 代理
    /// </summary>
    public static T? ToVirtual<T>(object? value) where T : HaxeVirtual
    {
        if (value is T typed)
        {
            return typed;
        }

        if (value is HashlinkObj obj)
        {
            try
            {
                return obj.AsHaxe().ToVirtual<T>();
            }
            catch (Exception ex) when (
                ex is InvalidCastException or NotSupportedException or InvalidOperationException)
            {
                return null;
            }
        }

        return null;
    }
}
