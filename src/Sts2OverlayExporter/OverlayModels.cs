namespace Sts2OverlayExporter;

public sealed class OverlayState
{
    public int SchemaVersion { get; set; } = 1;
    public string GameVersion { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool InCombat { get; set; }
    public string? Status { get; set; }
    public bool SavePathUnified { get; set; } = true;
    public string RunKey { get; set; } = "";
    public int Floor { get; set; }
    public int Turn { get; set; }
    public PlayerState? Player { get; set; }
    public RunTotals RunTotals { get; set; } = new();
    public CombatTotals CombatTotals { get; set; } = new();
    public List<PlayerTotals> PlayerTotals { get; set; } = [];
    public BestCards Best { get; set; } = new();
    public List<EnemyState> Enemies { get; set; } = [];
    public List<HandCard> Hand { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public sealed class PlayerState
{
    public int CurrentHp { get; set; }
    public int MaxHp { get; set; }
    public int Block { get; set; }
    public int Energy { get; set; }
    public int MaxEnergy { get; set; }
}

public sealed class CombatTotals
{
    public int DamageDealt { get; set; }
    public int DamageTaken { get; set; }
    public int BlockGained { get; set; }
    public int CardsPlayed { get; set; }
}

public sealed class RunTotals
{
    public int DamageDealt { get; set; }
    public int DamageTaken { get; set; }
}

public sealed class PlayerTotals
{
    public ulong PlayerId { get; set; }
    public string DisplayName { get; set; } = "";
    public int DamageDealt { get; set; }
    public int DamageTaken { get; set; }
}

public sealed class BestCards
{
    public BestCard? Damage { get; set; }
    public BestCard? Block { get; set; }
}

public sealed class BestCard
{
    public string Name { get; set; } = "";
    public int Value { get; set; }
}

public sealed class EnemyState
{
    public string Name { get; set; } = "";
    public int CurrentHp { get; set; }
    public int MaxHp { get; set; }
    public int Block { get; set; }
    public bool IsAlive { get; set; }
}

public sealed class HandCard
{
    public string Name { get; set; } = "";
    public int Cost { get; set; }
    public int Damage { get; set; }
    public int Block { get; set; }
    public bool Playable { get; set; }
}
