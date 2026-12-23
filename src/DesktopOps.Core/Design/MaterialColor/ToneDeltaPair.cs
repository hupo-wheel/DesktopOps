namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>色调差配对中两个角色的相对顺序。</summary>
internal enum ToneDeltaPolarity
{
    Nearer,
    Lighter,
    Darker,
}

/// <summary>官方 ToneDeltaPair：约束一对角色（如 Primary 与 PrimaryContainer）的色调差。</summary>
internal sealed class ToneDeltaPair
{
    public ToneDeltaPair(
        DynamicColor roleA, DynamicColor roleB, double delta, ToneDeltaPolarity polarity, bool stayTogether)
    {
        RoleA = roleA;
        RoleB = roleB;
        Delta = delta;
        Polarity = polarity;
        StayTogether = stayTogether;
    }

    public DynamicColor RoleA { get; }

    public DynamicColor RoleB { get; }

    public double Delta { get; }

    public ToneDeltaPolarity Polarity { get; }

    public bool StayTogether { get; }
}
