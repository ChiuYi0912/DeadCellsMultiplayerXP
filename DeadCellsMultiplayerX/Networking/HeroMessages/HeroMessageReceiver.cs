namespace DeadCellsMultiplayerX.Networking.HeroMessages;

using System.Globalization;
using System.Text;
using DeadCellsMultiplayerX.Engine.Utilities;

internal sealed class HeroMessageReceiver<TContext, TResult> : IDisposable
{
    private const string CATALOG_NOT_SEALED = "Seal the message catalog before creating a receiver.";
    private const string BINDINGS_SEALED = "The receiver bindings are sealed.";
    private const string BINDINGS_NOT_SEALED = "Seal receiver bindings before receiving messages.";
    private const string DISALLOWED_BINDING = "Message {0} is not an incoming message for this receiver.";
    private const string DUPLICATE_HANDLER = "Message {0} already has a handler.";
    private const string MISSING_HANDLER = "Missing handler for message {0} ({1}).";
    private const string UNKNOWN_INCOMING_MESSAGE = "Unknown or disallowed incoming message TypeId: {0}.";
    private const string RECEIVER_DISPOSED = "The hero message receiver is disposed.";

    private static readonly CompositeFormat DisallowedBindingFormat = CompositeFormat.Parse(DISALLOWED_BINDING);
    private static readonly CompositeFormat DuplicateHandlerFormat = CompositeFormat.Parse(DUPLICATE_HANDLER);
    private static readonly CompositeFormat MissingHandlerFormat = CompositeFormat.Parse(MISSING_HANDLER);
    private static readonly CompositeFormat UnknownIncomingMessageFormat = CompositeFormat.Parse(UNKNOWN_INCOMING_MESSAGE);

    private readonly HeroMessageCatalog catalog;
    private readonly HeroMessageDirection incomingDirection;
    private readonly Dictionary<uint, Func<TContext, ReadOnlyMemory<byte>, TResult>> handlers = [];
    private bool bindingsSealed;
    private bool disposed;

    public HeroMessageReceiver(HeroMessageCatalog catalog, HeroMessageDirection direction)
    {
        HeroMessageCatalog.ValidateDirection(direction);
        if (!catalog.IsSealed)
        {
            Dialog.ReportError(new ArgumentException(CATALOG_NOT_SEALED, nameof(catalog)));
        }

        this.catalog = catalog;
        this.incomingDirection = direction;
    }

    public void Bind<TData>(Func<TContext, TData, TResult> handler) where TData : class
    {
        this.EnsureNotDisposed();
        if (this.bindingsSealed)
        {
            Dialog.ReportError(new InvalidOperationException(BINDINGS_SEALED));
        }

        var definition = this.catalog.Get<TData>();
        if (definition.Direction != this.incomingDirection)
        {
            Dialog.ReportError(new InvalidOperationException(
                string.Format(CultureInfo.InvariantCulture, DisallowedBindingFormat, definition.TypeId)));
        }

        if (!this.handlers.TryAdd(definition.TypeId, (context, payload) =>
            {
                var data = HeroMessageCodec.DecodePayload<TData>(definition, payload);
                return handler(context, data);
            }))
        {
            Dialog.ReportError(new InvalidOperationException(
                string.Format(CultureInfo.InvariantCulture, DuplicateHandlerFormat, definition.TypeId)));
        }
    }

    public void Seal()
    {
        this.EnsureNotDisposed();
        foreach (var definition in this.catalog.Definitions)
        {
            if (definition.Direction == this.incomingDirection && !this.handlers.ContainsKey(definition.TypeId))
            {
                Dialog.ReportError(new InvalidOperationException(
                    string.Format(CultureInfo.InvariantCulture, MissingHandlerFormat, definition.TypeId, definition.DataType.Name)));
            }
        }

        this.bindingsSealed = true;
    }

    public TResult Receive(uint typeId, ReadOnlyMemory<byte> payload, TContext context)
    {
        this.EnsureNotDisposed();
        if (!this.bindingsSealed)
        {
            Dialog.ReportError(new InvalidOperationException(BINDINGS_NOT_SEALED));
        }

        if (!this.handlers.TryGetValue(typeId, out var handler))
        {
            Dialog.ReportError(new InvalidDataException(
                string.Format(CultureInfo.InvariantCulture, UnknownIncomingMessageFormat, typeId)));
        }

        return handler(context, payload);
    }

    public void Dispose()
    {
        this.disposed = true;
        this.handlers.Clear();
    }

    private void EnsureNotDisposed()
    {
        if (this.disposed)
        {
            Dialog.ReportError(new ObjectDisposedException(this.GetType().FullName, RECEIVER_DISPOSED));
        }
    }
}
