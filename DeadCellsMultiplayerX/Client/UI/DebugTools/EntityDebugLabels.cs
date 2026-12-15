namespace DeadCellsMultiplayerX.Client.UI.DebugTools;

using dc;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World.Entities;
using DeadCellsMultiplayerX.Contracts.Entities;
using DeadCellsMultiplayerX.Contracts.EntityEvents;
using DeadCellsMultiplayerX.Diagnostics;
using HaxeProxy.Runtime;
using ModCore.Utilities;

internal sealed class EntityDebugLabels(ClientEntityStore store)
{
    private const long UPDATE_INTERVAL_MS = 150;

    private readonly ClientEntityStore store = store;
    private readonly Dictionary<EntityKind, IEntityDebugTextProvider> providers = [];
    private readonly Dictionary<uint, Entry> active = [];

    private long lastUpdateMs;
    private bool visible;

    private sealed class Entry
    {
        public required IEntityDebugTextProvider Provider { get; init; }
        public string Text { get; set; } = string.Empty;
    }

    public void Register(IEntityDebugTextProvider provider)
    {
        if (provider == null)
        {
            return;
        }

        this.providers[provider.Kind] = provider;
    }

    /// <summary>
    /// 实体创建后开始跟踪
    /// </summary>
    public void OnCreated(ClientEntityRecord record)
    {
        if (!record.Created)
        {
            return;
        }

        if (!this.providers.TryGetValue(record.Kind, out var provider))
        {
            return;
        }

        this.active[record.NetId] = new Entry
        {
            Provider = provider,
        };
    }

    public void OnRemoved(ClientEntityRecord record)
    {
        if (record == null)
        {
            return;
        }

        this.active.Remove(record.NetId);
    }

    /// <summary>
    /// 实体事件按类型分发
    /// </summary>
    public void OnEntityEvent(EntityEvent evt)
    {
        if (evt == null)
        {
            return;
        }

        if (this.providers.TryGetValue(evt.EntityKind, out var provider))
        {
            provider.OnEvent(evt);
        }
    }

    public void Reset()
    {
        this.active.Clear();

        foreach (var provider in this.providers.Values)
        {
            provider.Reset();
        }
    }

    public void Tick(long nowMs)
    {
        var show = DebugFlags.Get("entityLabels");
        var showDiffersFromVisible = show != this.visible;
        if (showDiffersFromVisible)
        {
            this.visible = show;
            if (!show)
            {
                this.ClearLabels();
            }
        }

        if (!show)
        {
            return;
        }

        var nowMsDifferenceBelowUpdateIntervalMs = nowMs - this.lastUpdateMs < UPDATE_INTERVAL_MS;
        if (nowMsDifferenceBelowUpdateIntervalMs)
        {
            return;
        }

        this.lastUpdateMs = nowMs;

        List<uint>? stale = null;

        foreach (var (netId, entry) in this.active)
        {
            if (this.store.Get(netId) is not Entity { destroyed: false } entity)
            {
                (stale ??= []).Add(netId);
                continue;
            }

            var text = entry.Provider.GetText(netId, entity, nowMs);

            if (string.IsNullOrEmpty(text))
            {
                var textIsEmpty = entry.Text.Length == 0;
                if (textIsEmpty)
                {
                    continue;
                }

                ClearLabel(entity, entry.Provider);
                entry.Text = string.Empty;
                continue;
            }

            var textMatchesExpectedText = entry.Text == text;
            if (textMatchesExpectedText)
            {
                continue;
            }

            entity.setGameplayLabel(
                text.AsHaxeString(),
                Ref<int>.In(entry.Provider.LabelColor));
            entry.Text = text;
        }

        if (stale == null)
        {
            return;
        }

        foreach (var netId in stale)
        {
            this.active.Remove(netId);
        }
    }

    private void ClearLabels()
    {
        foreach (var (netId, entry) in this.active)
        {
            if (this.store.Get(netId) is not Entity { destroyed: false } entity)
            {
                continue;
            }

            var textIsEmptyNow = entry.Text.Length == 0;
            if (textIsEmptyNow)
            {
                continue;
            }

            ClearLabel(entity, entry.Provider);
            entry.Text = string.Empty;
        }
    }

    private static void ClearLabel(
        Entity entity, IEntityDebugTextProvider provider)
        => entity.setGameplayLabel(null, Ref<int>.In(provider.LabelColor));
}
