namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// Material 3 动态配色方案的角色表（49 个角色，对齐官方 MaterialDynamicColors 2021 规范）。
/// 默认 <see cref="FromSeed"/> 使用 TonalSpot 方案、标准对比度；<see cref="FromDynamic"/> 支持
/// 9 种方案、亮/暗与 4 档对比度。
/// </summary>
public sealed record Md3Scheme
{
    private Md3Scheme()
    {
    }

    public uint Primary { get; private init; }

    public uint OnPrimary { get; private init; }

    public uint PrimaryContainer { get; private init; }

    public uint OnPrimaryContainer { get; private init; }

    public uint Secondary { get; private init; }

    public uint OnSecondary { get; private init; }

    public uint SecondaryContainer { get; private init; }

    public uint OnSecondaryContainer { get; private init; }

    public uint Tertiary { get; private init; }

    public uint OnTertiary { get; private init; }

    public uint TertiaryContainer { get; private init; }

    public uint OnTertiaryContainer { get; private init; }

    public uint Error { get; private init; }

    public uint OnError { get; private init; }

    public uint ErrorContainer { get; private init; }

    public uint OnErrorContainer { get; private init; }

    public uint Background { get; private init; }

    public uint OnBackground { get; private init; }

    public uint Surface { get; private init; }

    public uint OnSurface { get; private init; }

    public uint SurfaceVariant { get; private init; }

    public uint OnSurfaceVariant { get; private init; }

    public uint Outline { get; private init; }

    public uint OutlineVariant { get; private init; }

    public uint InverseSurface { get; private init; }

    public uint InverseOnSurface { get; private init; }

    public uint InversePrimary { get; private init; }

    public uint Scrim { get; private init; }

    public uint Shadow { get; private init; }

    public uint SurfaceDim { get; private init; }

    public uint SurfaceBright { get; private init; }

    public uint SurfaceContainerLowest { get; private init; }

    public uint SurfaceContainerLow { get; private init; }

    public uint SurfaceContainer { get; private init; }

    public uint SurfaceContainerHigh { get; private init; }

    public uint SurfaceContainerHighest { get; private init; }

    public uint SurfaceTint { get; private init; }

    public uint PrimaryFixed { get; private init; }

    public uint PrimaryFixedDim { get; private init; }

    public uint OnPrimaryFixed { get; private init; }

    public uint OnPrimaryFixedVariant { get; private init; }

    public uint SecondaryFixed { get; private init; }

    public uint SecondaryFixedDim { get; private init; }

    public uint OnSecondaryFixed { get; private init; }

    public uint OnSecondaryFixedVariant { get; private init; }

    public uint TertiaryFixed { get; private init; }

    public uint TertiaryFixedDim { get; private init; }

    public uint OnTertiaryFixed { get; private init; }

    public uint OnTertiaryFixedVariant { get; private init; }

    /// <summary>用默认 TonalSpot 方案、标准对比度生成角色表。</summary>
    public static Md3Scheme FromSeed(uint seedArgb, bool isDark)
        => FromSeed(seedArgb, isDark, DynamicSchemeVariant.TonalSpot, 0.0);

    /// <summary>按指定方案与对比度生成角色表。</summary>
    /// <param name="seedArgb">种子色（0xAARRGGBB）。</param>
    /// <param name="isDark">是否深色。</param>
    /// <param name="variant">动态方案。</param>
    /// <param name="contrastLevel">对比度档位：-1（减弱）/ 0（标准）/ 0.5（中等）/ 1（高）。</param>
    public static Md3Scheme FromSeed(
        uint seedArgb, bool isDark, DynamicSchemeVariant variant, double contrastLevel)
    {
        var opaqueSeed = 0xFF000000u | (seedArgb & 0x00FFFFFFu);
        return FromDynamic(DynamicSchemeFactory.Create(opaqueSeed, variant, isDark, contrastLevel));
    }

    internal static Md3Scheme FromDynamic(DynamicScheme scheme)
    {
        ArgumentNullException.ThrowIfNull(scheme);
        return new Md3Scheme
        {
            Primary = scheme.GetArgb(MaterialDynamicColors.Primary),
            OnPrimary = scheme.GetArgb(MaterialDynamicColors.OnPrimary),
            PrimaryContainer = scheme.GetArgb(MaterialDynamicColors.PrimaryContainer),
            OnPrimaryContainer = scheme.GetArgb(MaterialDynamicColors.OnPrimaryContainer),
            Secondary = scheme.GetArgb(MaterialDynamicColors.Secondary),
            OnSecondary = scheme.GetArgb(MaterialDynamicColors.OnSecondary),
            SecondaryContainer = scheme.GetArgb(MaterialDynamicColors.SecondaryContainer),
            OnSecondaryContainer = scheme.GetArgb(MaterialDynamicColors.OnSecondaryContainer),
            Tertiary = scheme.GetArgb(MaterialDynamicColors.Tertiary),
            OnTertiary = scheme.GetArgb(MaterialDynamicColors.OnTertiary),
            TertiaryContainer = scheme.GetArgb(MaterialDynamicColors.TertiaryContainer),
            OnTertiaryContainer = scheme.GetArgb(MaterialDynamicColors.OnTertiaryContainer),
            Error = scheme.GetArgb(MaterialDynamicColors.Error),
            OnError = scheme.GetArgb(MaterialDynamicColors.OnError),
            ErrorContainer = scheme.GetArgb(MaterialDynamicColors.ErrorContainer),
            OnErrorContainer = scheme.GetArgb(MaterialDynamicColors.OnErrorContainer),
            Background = scheme.GetArgb(MaterialDynamicColors.Background),
            OnBackground = scheme.GetArgb(MaterialDynamicColors.OnBackground),
            Surface = scheme.GetArgb(MaterialDynamicColors.Surface),
            OnSurface = scheme.GetArgb(MaterialDynamicColors.OnSurface),
            SurfaceVariant = scheme.GetArgb(MaterialDynamicColors.SurfaceVariant),
            OnSurfaceVariant = scheme.GetArgb(MaterialDynamicColors.OnSurfaceVariant),
            Outline = scheme.GetArgb(MaterialDynamicColors.Outline),
            OutlineVariant = scheme.GetArgb(MaterialDynamicColors.OutlineVariant),
            InverseSurface = scheme.GetArgb(MaterialDynamicColors.InverseSurface),
            InverseOnSurface = scheme.GetArgb(MaterialDynamicColors.InverseOnSurface),
            InversePrimary = scheme.GetArgb(MaterialDynamicColors.InversePrimary),
            Scrim = scheme.GetArgb(MaterialDynamicColors.Scrim),
            Shadow = scheme.GetArgb(MaterialDynamicColors.Shadow),
            SurfaceDim = scheme.GetArgb(MaterialDynamicColors.SurfaceDim),
            SurfaceBright = scheme.GetArgb(MaterialDynamicColors.SurfaceBright),
            SurfaceContainerLowest = scheme.GetArgb(MaterialDynamicColors.SurfaceContainerLowest),
            SurfaceContainerLow = scheme.GetArgb(MaterialDynamicColors.SurfaceContainerLow),
            SurfaceContainer = scheme.GetArgb(MaterialDynamicColors.SurfaceContainer),
            SurfaceContainerHigh = scheme.GetArgb(MaterialDynamicColors.SurfaceContainerHigh),
            SurfaceContainerHighest = scheme.GetArgb(MaterialDynamicColors.SurfaceContainerHighest),
            SurfaceTint = scheme.GetArgb(MaterialDynamicColors.SurfaceTint),
            PrimaryFixed = scheme.GetArgb(MaterialDynamicColors.PrimaryFixed),
            PrimaryFixedDim = scheme.GetArgb(MaterialDynamicColors.PrimaryFixedDim),
            OnPrimaryFixed = scheme.GetArgb(MaterialDynamicColors.OnPrimaryFixed),
            OnPrimaryFixedVariant = scheme.GetArgb(MaterialDynamicColors.OnPrimaryFixedVariant),
            SecondaryFixed = scheme.GetArgb(MaterialDynamicColors.SecondaryFixed),
            SecondaryFixedDim = scheme.GetArgb(MaterialDynamicColors.SecondaryFixedDim),
            OnSecondaryFixed = scheme.GetArgb(MaterialDynamicColors.OnSecondaryFixed),
            OnSecondaryFixedVariant = scheme.GetArgb(MaterialDynamicColors.OnSecondaryFixedVariant),
            TertiaryFixed = scheme.GetArgb(MaterialDynamicColors.TertiaryFixed),
            TertiaryFixedDim = scheme.GetArgb(MaterialDynamicColors.TertiaryFixedDim),
            OnTertiaryFixed = scheme.GetArgb(MaterialDynamicColors.OnTertiaryFixed),
            OnTertiaryFixedVariant = scheme.GetArgb(MaterialDynamicColors.OnTertiaryFixedVariant),
        };
    }
}
