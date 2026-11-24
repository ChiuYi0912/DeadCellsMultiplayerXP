namespace DeadCellsMultiplayerX.Networking.HeroMessages;

internal sealed class HeroMessageReceiver<TContext, TResult> : IDisposable
{
    private readonly HeroMessageCodec codec;
    private readonly HeroMessageDirection direction;
    private readonly Dictionary<uint, Func<TContext, ReadOnlyMemory<byte>, TResult>> handlers = [];
    private bool sealedBindings;
    private bool disposed;

    public HeroMessageReceiver(HeroMessageCodec codec, HeroMessageDirection direction)
    {
        ArgumentNullException.ThrowIfNull(codec);
        HeroMessageCatalog.ValidateDirection(direction);
        this.codec = codec;
        this.direction = direction;
    }

    public void Bind<TData>(Func<TContext, TData, TResult> handler) where TData : class
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        ArgumentNullException.ThrowIfNull(handler);
        if (this.sealedBindings)
        {
            throw new InvalidOperationException("The receiver bindings are sealed.");
        }

        var definition = this.codec.Catalog.Get<TData>();
        if (definition.Direction != this.direction)
        {
            throw new InvalidOperationException($"Message {definition.TypeId} is not an incoming message for this receiver.");
        }

        if (!this.handlers.TryAdd(definition.TypeId,
                (context, payload) => handler(context, this.codec.Decode<TData>(definition.TypeId, payload, this.direction))))
        {
            throw new InvalidOperationException($"Message {definition.TypeId} already has a handler.");
        }
    }

    public void Seal()
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        foreach (var definition in this.codec.Catalog.Definitions)
        {
            if (definition.Direction == this.direction && !this.handlers.ContainsKey(definition.TypeId))
            {
                throw new InvalidOperationException($"Missing handler for message {definition.TypeId} ({definition.DataType.Name}).");
            }
        }

        this.sealedBindings = true;
    }

    public TResult Receive(uint typeId, ReadOnlyMemory<byte> payload, TContext context)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        if (!this.sealedBindings)
        {
            throw new InvalidOperationException("Seal receiver bindings before receiving messages.");
        }

        if (!this.handlers.TryGetValue(typeId, out var handler))
        {
            throw new InvalidDataException($"Unknown or disallowed incoming message TypeId: {typeId}.");
        }

        // Decode must finish before entering business code. Handler exceptions propagate unchanged.
        return handler(context, payload);
    }

    public void Dispose()
    {
        this.disposed = true;
        this.handlers.Clear();
    }
}
