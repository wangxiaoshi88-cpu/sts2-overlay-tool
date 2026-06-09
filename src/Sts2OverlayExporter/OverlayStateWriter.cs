using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace Sts2OverlayExporter;

internal static class OverlayStateWriter
{
    private static readonly string StateDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SlayTheSpire2",
        "overlay");

    private static readonly string StatePath = Path.Combine(StateDirectory, "state.json");
    private static readonly string RunTotalsPath = Path.Combine(StateDirectory, "run_totals.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private static readonly object Sync = new();
    private static readonly RunTotals CurrentRunTotals = new();
    private static readonly CombatTotals CurrentCombatTotals = new();
    private static readonly Dictionary<ulong, PlayerTotals> CurrentPlayerTotals = [];
    private static string _currentRunKey = "";
    private static bool _runTotalsLoaded;
    private static DateTimeOffset _lastWriteUtc = DateTimeOffset.MinValue;

    public static void ResetCombat(CombatState? state)
    {
        EnsureRunContext(state);
        lock (Sync)
        {
            CurrentCombatTotals.DamageDealt = 0;
            CurrentCombatTotals.DamageTaken = 0;
            CurrentCombatTotals.BlockGained = 0;
            CurrentCombatTotals.CardsPlayed = 0;
        }

        PublishSnapshot(force: true, state);
    }

    public static void EndCombat()
    {
        lock (Sync)
        {
            CurrentCombatTotals.DamageDealt = 0;
            CurrentCombatTotals.DamageTaken = 0;
            CurrentCombatTotals.BlockGained = 0;
            CurrentCombatTotals.CardsPlayed = 0;
        }

        WriteState(new OverlayState { InCombat = false, Status = "等待战斗" }, force: true);
    }

    public static void AddDamageDealt(int amount, Creature? dealer = null, CardModel? cardSource = null)
    {
        if (amount <= 0)
        {
            return;
        }

        var state = TryGetCombatState();
        EnsureRunContext(state);
        lock (Sync)
        {
            CurrentRunTotals.DamageDealt += amount;
            CurrentCombatTotals.DamageDealt += amount;
            var player = ResolveDamageOwner(state, dealer, cardSource);
            if (player is not null)
            {
                GetOrCreatePlayerTotals(player, state).DamageDealt += amount;
            }
        }

        SaveRunTotals();
        PublishSnapshot();
    }

    public static void AddDamageTaken(int amount, Creature? receiver = null)
    {
        if (amount <= 0)
        {
            return;
        }

        var state = TryGetCombatState();
        EnsureRunContext(state);
        lock (Sync)
        {
            CurrentRunTotals.DamageTaken += amount;
            CurrentCombatTotals.DamageTaken += amount;
            var player = ResolvePlayerByCreature(state, receiver);
            if (player is not null)
            {
                GetOrCreatePlayerTotals(player, state).DamageTaken += amount;
            }
        }

        SaveRunTotals();
        PublishSnapshot();
    }

    public static void AddBlockGained(int amount)
    {
        if (amount <= 0)
        {
            return;
        }

        lock (Sync)
        {
            CurrentCombatTotals.BlockGained += amount;
        }

        PublishSnapshot();
    }

    public static void AddCardPlayed()
    {
        lock (Sync)
        {
            CurrentCombatTotals.CardsPlayed += 1;
        }

        PublishSnapshot();
    }

    public static void PublishStatus(string status)
    {
        WriteState(new OverlayState { InCombat = false, Status = status }, force: true);
    }

    public static void PublishSnapshot(bool force = false, CombatState? knownState = null)
    {
        try
        {
            var manager = CombatManager.Instance;
            var state = knownState ?? TryGetCombatState();
            if (state is null || manager is null || !manager.IsInProgress)
            {
                WriteState(new OverlayState { InCombat = false, Status = "等待战斗" }, force);
                return;
            }

            WriteState(BuildState(state), force);
        }
        catch (Exception ex)
        {
            WriteState(new OverlayState
            {
                InCombat = false,
                Status = "数据源异常: " + ex.GetType().Name,
                Warnings = [ex.Message]
            }, force: true);
        }
    }

    private static OverlayState BuildState(CombatState state)
    {
        EnsureRunContext(state);
        var player = state.Players.FirstOrDefault();
        var playerCombat = player?.PlayerCombatState;
        var playerCreature = player?.Creature;
        var hand = playerCombat?.Hand.Cards ?? [];
        var energy = playerCombat?.Energy ?? 0;
        var target = state.HittableEnemies.FirstOrDefault() ?? state.Enemies.FirstOrDefault(e => e.IsAlive);

        var handCards = hand.Select(card => ToHandCard(card, energy, target)).ToList();
        var bestDamage = handCards.Where(c => c.Playable && c.Damage > 0).OrderByDescending(c => c.Damage).FirstOrDefault();
        var bestBlock = handCards.Where(c => c.Playable && c.Block > 0).OrderByDescending(c => c.Block).FirstOrDefault();

        return new OverlayState
        {
            GameVersion = typeof(CombatManager).Assembly.GetName().Version?.ToString() ?? "",
            UpdatedAt = DateTimeOffset.UtcNow,
            InCombat = true,
            Status = "战斗中",
            RunKey = _currentRunKey,
            Floor = ReadIntProperty(state.RunState, "TotalFloor"),
            Turn = state.RoundNumber,
            Player = playerCreature is null
                ? null
                : new PlayerState
                {
                    CurrentHp = playerCreature.CurrentHp,
                    MaxHp = playerCreature.MaxHp,
                    Block = playerCreature.Block,
                    Energy = energy,
                    MaxEnergy = playerCombat?.MaxEnergy ?? player?.MaxEnergy ?? 0
                },
            RunTotals = CloneRunTotals(),
            CombatTotals = CloneCombatTotals(),
            PlayerTotals = ClonePlayerTotals(),
            Best = new BestCards
            {
                Damage = bestDamage is null ? null : new BestCard { Name = bestDamage.Name, Value = bestDamage.Damage },
                Block = bestBlock is null ? null : new BestCard { Name = bestBlock.Name, Value = bestBlock.Block }
            },
            Enemies = state.Enemies.Select(e => new EnemyState
            {
                Name = SafeName(e.Name),
                CurrentHp = e.CurrentHp,
                MaxHp = e.MaxHp,
                Block = e.Block,
                IsAlive = e.IsAlive
            }).ToList(),
            Hand = handCards
        };
    }

    private static HandCard ToHandCard(CardModel card, int energy, Creature? target)
    {
        var cost = ResolveCost(card, energy);
        return new HandCard
        {
            Name = SafeName(card.Title),
            Cost = cost,
            Damage = GetCardDamage(card, target),
            Block = GetCardBlock(card, target),
            Playable = cost <= energy && ReadBoolProperty(card, "IsPlayable", defaultValue: true)
        };
    }

    private static int ResolveCost(CardModel card, int energy)
    {
        try
        {
            return card.EnergyCost.CostsX ? energy : Math.Max(0, card.EnergyCost.GetResolved());
        }
        catch
        {
            return Math.Max(0, ReadIntProperty(card, "CanonicalEnergyCost"));
        }
    }

    private static int GetCardDamage(CardModel card, Creature? target)
    {
        var vars = card.DynamicVars;
        return Math.Max(
            ReadDynamicInt(ReadDynamicProperty(vars, "Damage"), target),
            Math.Max(ReadDynamicInt(ReadDynamicProperty(vars, "CalculatedDamage"), target), ReadDynamicInt(ReadDynamicProperty(vars, "ExtraDamage"), target)));
    }

    private static int GetCardBlock(CardModel card, Creature? target)
    {
        var vars = card.DynamicVars;
        return Math.Max(ReadDynamicInt(ReadDynamicProperty(vars, "Block"), target), ReadDynamicInt(ReadDynamicProperty(vars, "CalculatedBlock"), target));
    }

    private static object? ReadDynamicProperty(object vars, string propertyName)
    {
        try
        {
            return vars.GetType()
                .GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(vars);
        }
        catch
        {
            return null;
        }
    }

    private static int ReadDynamicInt(object? value, Creature? target)
    {
        if (value is null)
        {
            return 0;
        }

        try
        {
            var type = value.GetType();
            var intValue = type.GetProperty("IntValue", BindingFlags.Instance | BindingFlags.Public);
            if (intValue is not null)
            {
                return Math.Max(0, Convert.ToInt32(intValue.GetValue(value)));
            }

            if (target is not null)
            {
                var calculate = type.GetMethod("Calculate", BindingFlags.Instance | BindingFlags.Public, [typeof(Creature)]);
                if (calculate is not null)
                {
                    return Math.Max(0, Convert.ToInt32(calculate.Invoke(value, [target])));
                }
            }

            if (value is IConvertible convertible)
            {
                return Math.Max(0, Convert.ToInt32(convertible));
            }
        }
        catch
        {
        }

        return 0;
    }

    private static int ReadIntProperty(object? source, string propertyName)
    {
        if (source is null)
        {
            return 0;
        }

        try
        {
            var property = source.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return property is null ? 0 : Convert.ToInt32(property.GetValue(source));
        }
        catch
        {
            return 0;
        }
    }

    private static bool ReadBoolProperty(object? source, string propertyName, bool defaultValue)
    {
        if (source is null)
        {
            return defaultValue;
        }

        try
        {
            var property = source.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return property is null ? defaultValue : Convert.ToBoolean(property.GetValue(source));
        }
        catch
        {
            return defaultValue;
        }
    }

    private static object? ReadProperty(object? source, string propertyName)
    {
        if (source is null)
        {
            return null;
        }

        try
        {
            return source.GetType()
                .GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?.GetValue(source);
        }
        catch
        {
            return null;
        }
    }

    private static string ReadStringProperty(object? source, string propertyName)
    {
        return ReadProperty(source, propertyName)?.ToString() ?? "";
    }

    private static CombatState? TryGetCombatState()
    {
        try
        {
            return CombatManager.Instance?.DebugOnlyGetState();
        }
        catch
        {
            return null;
        }
    }

    private static void EnsureRunContext(CombatState? state)
    {
        if (state?.RunState is null)
        {
            LoadRunTotalsIfNeeded();
            return;
        }

        var runKey = BuildRunKey(state);
        lock (Sync)
        {
            if (_currentRunKey == runKey)
            {
                RefreshKnownPlayers(state);
                return;
            }
        }

        LoadRunTotalsIfNeeded();
        lock (Sync)
        {
            if (_currentRunKey == runKey)
            {
                RefreshKnownPlayers(state);
                return;
            }

            if (IsCompatibleRunKey(_currentRunKey, runKey))
            {
                _currentRunKey = runKey;
                RefreshKnownPlayers(state);
                SaveRunTotals();
                return;
            }

            _currentRunKey = runKey;
            CurrentRunTotals.DamageDealt = 0;
            CurrentRunTotals.DamageTaken = 0;
            CurrentPlayerTotals.Clear();
            RefreshKnownPlayers(state);
        }

        SaveRunTotals();
    }

    private static string BuildRunKey(CombatState state)
    {
        var runState = state.RunState;
        var rng = ReadProperty(runState, "Rng");
        var seed = ReadStringProperty(rng, "StringSeed");
        if (string.IsNullOrWhiteSpace(seed))
        {
            seed = ReadStringProperty(rng, "Seed");
        }

        var gameMode = ReadProperty(runState, "GameMode")?.ToString() ?? "";
        var ascension = ReadIntProperty(runState, "AscensionLevel");
        if (!string.IsNullOrWhiteSpace(seed))
        {
            return string.Join("|", ["run", seed, gameMode, ascension.ToString()]);
        }

        seed = "runtime-" + RuntimeHelpers.GetHashCode(runState).ToString("X");
        var playerIds = state.Players
            .Select(p => p.NetId.ToString())
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        return string.Join("|", ["run", seed, gameMode, ascension.ToString(), string.Join(",", playerIds)]);
    }

    private static bool IsCompatibleRunKey(string existingKey, string newKey)
    {
        if (string.IsNullOrWhiteSpace(existingKey) || string.IsNullOrWhiteSpace(newKey))
        {
            return false;
        }

        return existingKey.StartsWith(newKey + "|", StringComparison.Ordinal);
    }

    private static void LoadRunTotalsIfNeeded()
    {
        lock (Sync)
        {
            if (_runTotalsLoaded)
            {
                return;
            }

            _runTotalsLoaded = true;
        }

        try
        {
            if (!File.Exists(RunTotalsPath))
            {
                return;
            }

            var store = JsonSerializer.Deserialize<RunTotalsStore>(File.ReadAllText(RunTotalsPath), JsonOptions);
            if (store is null)
            {
                return;
            }

            lock (Sync)
            {
                _currentRunKey = store.RunKey ?? "";
                CurrentRunTotals.DamageDealt = store.RunTotals?.DamageDealt ?? 0;
                CurrentRunTotals.DamageTaken = store.RunTotals?.DamageTaken ?? 0;
                CurrentPlayerTotals.Clear();
                foreach (var player in store.PlayerTotals ?? [])
                {
                    CurrentPlayerTotals[player.PlayerId] = player;
                }
            }
        }
        catch
        {
        }
    }

    private static void SaveRunTotals()
    {
        try
        {
            Directory.CreateDirectory(StateDirectory);
            RunTotals runTotals;
            List<PlayerTotals> playerTotals;
            string runKey;
            lock (Sync)
            {
                runKey = _currentRunKey;
                runTotals = CloneRunTotalsUnsafe();
                playerTotals = ClonePlayerTotalsUnsafe();
            }

            var store = new RunTotalsStore
            {
                RunKey = runKey,
                RunTotals = runTotals,
                PlayerTotals = playerTotals
            };
            var json = JsonSerializer.Serialize(store, JsonOptions);
            var tmp = RunTotalsPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, RunTotalsPath, overwrite: true);
        }
        catch
        {
        }
    }

    private static void RefreshKnownPlayers(CombatState state)
    {
        foreach (var player in state.Players)
        {
            GetOrCreatePlayerTotals(player, state);
        }
    }

    private static PlayerTotals GetOrCreatePlayerTotals(Player player, CombatState? state)
    {
        if (!CurrentPlayerTotals.TryGetValue(player.NetId, out var totals))
        {
            totals = new PlayerTotals { PlayerId = player.NetId };
            CurrentPlayerTotals[player.NetId] = totals;
        }

        totals.DisplayName = ResolvePlayerDisplayName(player, state);
        return totals;
    }

    private static Player? ResolveDamageOwner(CombatState? state, Creature? dealer, CardModel? cardSource)
    {
        if (cardSource?.Owner is Player cardOwner)
        {
            return cardOwner;
        }

        return ResolvePlayerByCreature(state, dealer);
    }

    private static Player? ResolvePlayerByCreature(CombatState? state, Creature? creature)
    {
        if (state is null || creature is null)
        {
            return null;
        }

        return state.Players.FirstOrDefault(p => ReferenceEquals(p.Creature, creature));
    }

    private static string ResolvePlayerDisplayName(Player player, CombatState? state)
    {
        var slot = state is null ? -1 : state.Players.ToList().FindIndex(p => p.NetId == player.NetId);
        var fallback = slot >= 0 ? $"Player {slot + 1}" : $"Player {player.NetId}";
        var creatureName = SafeName(player.Creature?.Name);
        if (creatureName != "?")
        {
            return creatureName;
        }

        var characterName = SafeName(ReadProperty(player.Character, "Name")?.ToString());
        return characterName == "?" ? fallback : characterName;
    }

    private static RunTotals CloneRunTotals()
    {
        lock (Sync)
        {
            return CloneRunTotalsUnsafe();
        }
    }

    private static RunTotals CloneRunTotalsUnsafe()
    {
        return new RunTotals
        {
            DamageDealt = CurrentRunTotals.DamageDealt,
            DamageTaken = CurrentRunTotals.DamageTaken
        };
    }

    private static CombatTotals CloneCombatTotals()
    {
        lock (Sync)
        {
            return new CombatTotals
            {
                DamageDealt = CurrentCombatTotals.DamageDealt,
                DamageTaken = CurrentCombatTotals.DamageTaken,
                BlockGained = CurrentCombatTotals.BlockGained,
                CardsPlayed = CurrentCombatTotals.CardsPlayed
            };
        }
    }

    private static List<PlayerTotals> ClonePlayerTotals()
    {
        lock (Sync)
        {
            return ClonePlayerTotalsUnsafe();
        }
    }

    private static List<PlayerTotals> ClonePlayerTotalsUnsafe()
    {
        return CurrentPlayerTotals.Values
            .OrderBy(p => p.DisplayName, StringComparer.Ordinal)
            .Select(p => new PlayerTotals
            {
                PlayerId = p.PlayerId,
                DisplayName = p.DisplayName,
                DamageDealt = p.DamageDealt,
                DamageTaken = p.DamageTaken
            })
            .ToList();
    }

    private static void WriteState(OverlayState state, bool force)
    {
        var now = DateTimeOffset.UtcNow;
        if (!force && now - _lastWriteUtc < TimeSpan.FromMilliseconds(100))
        {
            return;
        }

        state.UpdatedAt = now;
        state.RunKey = string.IsNullOrWhiteSpace(state.RunKey) ? _currentRunKey : state.RunKey;
        state.RunTotals ??= CloneRunTotals();
        state.CombatTotals ??= CloneCombatTotals();
        state.PlayerTotals ??= ClonePlayerTotals();
        Directory.CreateDirectory(StateDirectory);

        var json = JsonSerializer.Serialize(state, JsonOptions);
        var tmp = StatePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, StatePath, overwrite: true);
        _lastWriteUtc = now;
    }

    private static string SafeName(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "?" : value.Trim();
    }
}

internal sealed class RunTotalsStore
{
    public string RunKey { get; set; } = "";
    public RunTotals? RunTotals { get; set; }
    public List<PlayerTotals>? PlayerTotals { get; set; }
}
