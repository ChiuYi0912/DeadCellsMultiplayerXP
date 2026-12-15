namespace DeadCellsMultiplayerX.Diagnostics;

#if DEBUG
using System.Diagnostics;
using DeadCellsMultiplayerX.Client.Guest.Session.Native.Levels.World;
using DeadCellsMultiplayerX.Client.Guest.Session.Recording;
using DeadCellsMultiplayerX.Client.Guest.Session;
using DeadCellsMultiplayerX.Client.Session;
using DeadCellsMultiplayerX.Contracts.Loot;
using DeadCellsMultiplayerX.Server;
using Microsoft.VisualStudio.Threading;
using ModCore.Events.Interfaces.Game;
using ModCore.Events;
using Serilog;

internal static class DebugLauncher
{
    private static string LauncherPath => Path.Combine(
        Path.GetDirectoryName(typeof(ModCore.Mods.ModBase).Assembly.Location)!,
        "startup", "DeadCellsModding.exe");

    private static ILogger Logger => field ??= Log.ForContext(nameof(DebugLauncher), nameof(DebugLauncher));

    private static string? autoAddr;
    private static string? playerName;

    public static bool IsTestClient => !string.IsNullOrEmpty(autoAddr);

    public static void Init()
    {
        var addr = Environment.GetEnvironmentVariable("DCMP_AUTOCONNECT");
        var name = Environment.GetEnvironmentVariable("DCMP_PLAYERNAME");

        if (!string.IsNullOrEmpty(addr))
        {
            autoAddr = addr;
            Logger.Information("auto-connect (env): {autoAddr}", autoAddr);
        }
        if (!string.IsNullOrEmpty(name))
        {
            playerName = name;
            Logger.Information("player name (env): {playerName}", playerName);
        }

        foreach (var a in Environment.GetCommandLineArgs())
        {
            if (a.StartsWith("--dcmp-autoconnect=", StringComparison.Ordinal))
            {
                autoAddr = a["--dcmp-autoconnect=".Length..];
            }
            else if (a.StartsWith("--dcmp-playername=", StringComparison.Ordinal))
            {
                playerName = a["--dcmp-playername=".Length..];
            }
        }
    }

    public static void StartTest(int clients = 2, string ip = "127.0.0.1", int port = 44567) => HoldAsync(StartTestAsync(clients, ip, port));

    private static async Task StartTestAsync(int clients, string ip, int port)
    {
        DebugFlags.ClearViaAnsi();

        Logger.Information("Host starting on {f1}:{f2}", ip, port);

        await ClientRuntime.Instance.StartHost(ip, port);

        await Task.Delay(500);

        var gc = ClientRuntime.Instance.CurrentGuestClient;
        if (gc == null)
        {
            return;
        }

        gc.SetReady(true);

        await Task.Delay(500);
        for (var i = 0; i < clients; i++)
        {
            LaunchClient(ip, port, i);
        }

        Logger.Information("Launched {f1} clients", clients);

        await AutoStartWhenReady(clients, timeoutMs: 120_000);

    }

    private static void LaunchClient(string ip, int port, int idx)
    {
        var psi = new ProcessStartInfo
        {
            FileName = LauncherPath,
            UseShellExecute = false,
        };

        psi.EnvironmentVariables["DCMP_AUTOCONNECT"] = $"{ip}:{port}";
        psi.EnvironmentVariables["DCMP_PLAYERNAME"] = $"TestPlayer{idx + 1}";

        psi.EnvironmentVariables.Remove("DCCM_MULTIPLAYER_NO_CLIENT");

        var p = Process.Start(psi);
        Logger.Information("Launched PID={f1} as TestPlayer{f2}", p?.Id, idx + 1);
    }

    private static async Task AutoStartWhenReady(int clientCount, int timeoutMs)
    {
        var expected = 1 + clientCount;
        var sw = Stopwatch.StartNew();

        var lastCount = -1;
        var lastReady = -1;

        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            await Task.Delay(500);

            var hc = ClientRuntime.Instance.CurrentHostClient;
            if (hc == null)
            {
                continue;
            }

            var guests = hc.LobbyInfo?.Guests;
            if (guests == null)
            {
                continue;
            }

            var count = guests.Count;
            var readyCount = 0;
            foreach (var kv in guests)
            {
                if (kv.Value.IsReady)
                {
                    readyCount++;
                }
            }

            var didLobbyReadinessChange = count != lastCount || readyCount != lastReady;
            if (didLobbyReadinessChange)
            {
                lastCount = count;
                lastReady = readyCount;
                Logger.Information(
                    "{f1}/{f2} players, {f3} ready, " +
                    "CanStart={f4}", count, expected, readyCount, hc.CanStartGame);
            }
            var shouldStartGame = count >= expected && readyCount >= expected && hc.CanStartGame;
            if (shouldStartGame)
            {
                Logger.Information("{Source} All ready, starting game...", nameof(DebugLauncher));
                await hc.StartGame();
                return;
            }
        }
    }

    public static void TriggerAutoJoin()
    {
        if (!IsTestClient)
        {
            // Explicit opt-in for a local Debug smoke run. Do not pass the trigger to the guest or Worker.
            var getEnvironmentVariableMatches1 = Environment.GetEnvironmentVariable("DCMP_LOCAL_TEST") == "1";
            if (getEnvironmentVariableMatches1)
            {
                Environment.SetEnvironmentVariable("DCMP_LOCAL_TEST", null);
                StartTest(clients: 1);
            }
            return;
        }

        var parts = autoAddr!.Split(':');
        var isEndpointIncomplete = parts.Length < 2;
        if (isEndpointIncomplete)
        {
            return;
        }

        var ip = parts[0];
        var port = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);

        Logger.Information(
            "Auto-joining {f1}:{f2} as {f3}", ip, port, playerName);

        autoAddr = null;

        HoldAsync(JoinAndReadyAsync(ip, port));
    }

    private static async Task JoinAndReadyAsync(string ip, int port)
    {
        Logger.Information("Starting guest...");
        await ClientRuntime.Instance.StartGuest(ip, port);

        await Task.Delay(500);

        var gc = ClientRuntime.Instance.CurrentGuestClient;
        if (gc == null)
        {
            return;
        }

        await Task.Delay(2000);

        gc.SetReady(true);
    }

    internal static void OnBaseline(GuestGameSession session, int epoch)
    {
        var epochMatches1 = epoch == 1;
        if (epochMatches1 && Environment.GetEnvironmentVariable("DCMP_LOCAL_TEST_LEVEL") is { Length: > 0 } level)
        {
            Environment.SetEnvironmentVariable("DCMP_LOCAL_TEST_LEVEL", null);
            HoldAsync(CheckRecoveryAndVote(session, level));
        }
    }

    private static async Task CheckRecoveryAndVote(GuestGameSession session, string level)
    {
        await Task.Delay(3000).ConfigureAwait(false);
        await ModCore.Modules.Game.SynchronizationContext;
        var isStaleWorld = session.IsDisposed || session.ClientWorld?.Epoch != 1;
        if (isStaleWorld)
        {
            return;
        }

        LogEventReceivers();
        WorldFrameDebug.DropServerFrames = 2;
        WorldFrameDebug.SkipClientUploads = 2;
        await Task.Delay(3000).ConfigureAwait(false);
        await ModCore.Modules.Game.SynchronizationContext;
        if (session.IsDisposed || session.ClientWorld?.Epoch != 1)
        {
            return;
        }

        var original = session.ClientWorld;
        var stats = original.CaptureStats();
        Logger.Information("Local test recovery before voting for {Level}: bundles={Bundles}, nacks={Nacks}, resyncs={Resyncs}, sequence={Sequence}, heroes={Heroes}, mobs={Mobs}, pending={Pending}",
            level, stats.BundleReceived, stats.NackSent, stats.ResyncCount, stats.LastDeliveredSequence,
            stats.Heroes, stats.Mobs, stats.PendingSpawns);
        Logger.Information("Local test loot: award={Award}, gold={Gold}", original.AppliedLootAward, dc.pr.Game.Class.ME.data.money);
        await session.Levels.SubmitLevelVote(level);
        await Task.Delay(10000).ConfigureAwait(false);
        await ModCore.Modules.Game.SynchronizationContext;
        if (session.IsDisposed || session.ClientWorld is not { } next)
        {
            return;
        }

        LogEventReceivers();
        stats = next.CaptureStats();
        Logger.Information("Local test after vote: oldDisposed={Disposed}, level={Level}, epoch={Epoch}, baseline={Baseline}, sequence={Sequence}, heroes={Heroes}, mobs={Mobs}, pending={Pending}",
            original.IsDisposed, stats.LevelId, stats.Epoch, stats.HasBaseline, stats.LastDeliveredSequence,
            stats.Heroes, stats.Mobs, stats.PendingSpawns);

        var shouldDisposeAsync = Environment.GetEnvironmentVariable("DCMP_LOCAL_TEST_LEAVE") == "1"
            && ClientRuntime.Instance.CurrentHostClient == null;
        if (shouldDisposeAsync)
        {
            await Task.Delay(6000).ConfigureAwait(false);
            await ModCore.Modules.Game.SynchronizationContext;
            if (session.IsDisposed || session.ClientWorld != next
                || ClientRuntime.Instance.CurrentGuestClient is not { } guest || guest.Session != session)
            {
                return;
            }
            session.LeaveGame();
            await guest.DisposeAsync();
            await ModCore.Modules.Game.SynchronizationContext;
            Logger.Information("Local test guest stopped: state={State}, worldDisposed={Disposed}", guest.State, next.IsDisposed);
            LogEventReceivers();
        }
    }

    private static void LogEventReceivers()
        => Logger.Information("Local test receivers: generation={Generation}, effects={Effects}, emitters={Emitters}, attacks={Attacks}",
            EventSystem.FindReceivers<IOnHeroGenerationChanged>().Count(),
            EventSystem.FindReceivers<IOnHeroVisualEffect>().Count(),
            EventSystem.FindReceivers<IOnHeroEmitterTracked>().Count(),
            EventSystem.FindReceivers<IOnHeroAttackEnded>().Count());

    private static async void HoldAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, " HoldAsync failed");
        }
    }
}

/// <summary>Only enabled by DCMP_LOCAL_TEST_LOOT in a local Debug Worker with a disposable save.</summary>
internal sealed class DebugLootDrop : IEventReceiver, IOnFrameUpdate
{
    private long readyAt;
    private bool spawned;

    void IOnFrameUpdate.OnFrameUpdate(double dt)
    {
        if (this.spawned || ServerRuntime.Instance?.Worlds?.CurrentWorld is not { IsRunning: true, Epoch: 1 } world)
        {
            return;
        }

        var heroesCountDiffersFrom2OrHasHeroes = world.Heroes.Heroes.Count != 2 || world.Heroes.Heroes.Any(h => !h.IsAlive || h.HeroGeneration < 0);
        if (heroesCountDiffersFrom2OrHasHeroes)
        {
            return;
        }
        var readyAtIsZero = this.readyAt == 0;
        if (readyAtIsZero)
        {
            this.readyAt = Environment.TickCount64 + 1000;
        }
        var tickCount64BelowReadyAt = Environment.TickCount64 < this.readyAt;
        if (tickCount64BelowReadyAt)
        {
            return;
        }

        this.spawned = true;
        var hero = world.Heroes.Heroes.First().Hero;
        var id = world.SpawnLoot(hero._level, new LootSpawnData
        {
            Kind = LootKind.Gold,
            Amount = 101,
            Cx = hero.cx,
            Cy = hero.cy,
        });
        Log.Information("Local test shared gold: netId={Id}, amount=101", id);
    }
}
#endif
