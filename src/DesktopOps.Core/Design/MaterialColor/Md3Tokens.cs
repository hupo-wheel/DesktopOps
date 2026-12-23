namespace DesktopOps.Core.Design.MaterialColor;

/// <summary>
/// 把 MD3 方案展开为界面消费的颜色 token（角色 + 状态层 + 禁用态）。
/// </summary>
public static class Md3Tokens
{
    /// <summary>未取到系统强调色时的默认种子（蓝）。</summary>
    public const uint DefaultSeed = 0xFF00639B;

    public const string KeyPrefix = "Md3.Color.";

    public static IReadOnlyDictionary<string, uint> Build(Md3Scheme scheme)
    {
        ArgumentNullException.ThrowIfNull(scheme);

        return new Dictionary<string, uint>(StringComparer.Ordinal)
        {
            [KeyPrefix + "Primary"] = scheme.Primary,
            [KeyPrefix + "OnPrimary"] = scheme.OnPrimary,
            [KeyPrefix + "PrimaryContainer"] = scheme.PrimaryContainer,
            [KeyPrefix + "OnPrimaryContainer"] = scheme.OnPrimaryContainer,
            [KeyPrefix + "Secondary"] = scheme.Secondary,
            [KeyPrefix + "OnSecondary"] = scheme.OnSecondary,
            [KeyPrefix + "SecondaryContainer"] = scheme.SecondaryContainer,
            [KeyPrefix + "OnSecondaryContainer"] = scheme.OnSecondaryContainer,
            [KeyPrefix + "Tertiary"] = scheme.Tertiary,
            [KeyPrefix + "OnTertiary"] = scheme.OnTertiary,
            [KeyPrefix + "TertiaryContainer"] = scheme.TertiaryContainer,
            [KeyPrefix + "OnTertiaryContainer"] = scheme.OnTertiaryContainer,
            [KeyPrefix + "Error"] = scheme.Error,
            [KeyPrefix + "OnError"] = scheme.OnError,
            [KeyPrefix + "ErrorContainer"] = scheme.ErrorContainer,
            [KeyPrefix + "OnErrorContainer"] = scheme.OnErrorContainer,
            [KeyPrefix + "Background"] = scheme.Background,
            [KeyPrefix + "OnBackground"] = scheme.OnBackground,
            [KeyPrefix + "Surface"] = scheme.Surface,
            [KeyPrefix + "OnSurface"] = scheme.OnSurface,
            [KeyPrefix + "SurfaceVariant"] = scheme.SurfaceVariant,
            [KeyPrefix + "OnSurfaceVariant"] = scheme.OnSurfaceVariant,
            [KeyPrefix + "Outline"] = scheme.Outline,
            [KeyPrefix + "OutlineVariant"] = scheme.OutlineVariant,
            [KeyPrefix + "InverseSurface"] = scheme.InverseSurface,
            [KeyPrefix + "InverseOnSurface"] = scheme.InverseOnSurface,
            [KeyPrefix + "InversePrimary"] = scheme.InversePrimary,
            [KeyPrefix + "Scrim"] = scheme.Scrim,
            [KeyPrefix + "Shadow"] = scheme.Shadow,
            [KeyPrefix + "SurfaceDim"] = scheme.SurfaceDim,
            [KeyPrefix + "SurfaceBright"] = scheme.SurfaceBright,
            [KeyPrefix + "SurfaceContainerLowest"] = scheme.SurfaceContainerLowest,
            [KeyPrefix + "SurfaceContainerLow"] = scheme.SurfaceContainerLow,
            [KeyPrefix + "SurfaceContainer"] = scheme.SurfaceContainer,
            [KeyPrefix + "SurfaceContainerHigh"] = scheme.SurfaceContainerHigh,
            [KeyPrefix + "SurfaceContainerHighest"] = scheme.SurfaceContainerHighest,
            [KeyPrefix + "SurfaceTint"] = scheme.SurfaceTint,
            [KeyPrefix + "PrimaryFixed"] = scheme.PrimaryFixed,
            [KeyPrefix + "PrimaryFixedDim"] = scheme.PrimaryFixedDim,
            [KeyPrefix + "OnPrimaryFixed"] = scheme.OnPrimaryFixed,
            [KeyPrefix + "OnPrimaryFixedVariant"] = scheme.OnPrimaryFixedVariant,
            [KeyPrefix + "SecondaryFixed"] = scheme.SecondaryFixed,
            [KeyPrefix + "SecondaryFixedDim"] = scheme.SecondaryFixedDim,
            [KeyPrefix + "OnSecondaryFixed"] = scheme.OnSecondaryFixed,
            [KeyPrefix + "OnSecondaryFixedVariant"] = scheme.OnSecondaryFixedVariant,
            [KeyPrefix + "TertiaryFixed"] = scheme.TertiaryFixed,
            [KeyPrefix + "TertiaryFixedDim"] = scheme.TertiaryFixedDim,
            [KeyPrefix + "OnTertiaryFixed"] = scheme.OnTertiaryFixed,
            [KeyPrefix + "OnTertiaryFixedVariant"] = scheme.OnTertiaryFixedVariant,

            [KeyPrefix + "PrimaryHover"] = Blend(scheme.Primary, scheme.OnPrimary, 0.08),
            [KeyPrefix + "PrimaryPressed"] = Blend(scheme.Primary, scheme.OnPrimary, 0.12),
            [KeyPrefix + "SecondaryContainerHover"] =
                Blend(scheme.SecondaryContainer, scheme.OnSecondaryContainer, 0.08),
            [KeyPrefix + "SecondaryContainerPressed"] =
                Blend(scheme.SecondaryContainer, scheme.OnSecondaryContainer, 0.12),
            [KeyPrefix + "OnSurfaceHover"] = WithAlpha(scheme.OnSurface, 0.08),
            [KeyPrefix + "OnSurfacePressed"] = WithAlpha(scheme.OnSurface, 0.12),
            [KeyPrefix + "OnSurfaceDisabled"] = WithAlpha(scheme.OnSurface, 0.38),
            [KeyPrefix + "OnSurfaceDisabledContainer"] = WithAlpha(scheme.OnSurface, 0.12),
            [KeyPrefix + "OnPrimaryDisabled"] = WithAlpha(scheme.OnPrimary, 0.38),
            [KeyPrefix + "Transparent"] = 0x00000000,
        };
    }

    /// <summary>按 sRGB 通道做状态层叠加：result = base*(1-alpha) + overlay*alpha。</summary>
    public static uint Blend(uint baseArgb, uint overlayArgb, double alpha)
    {
        var r = MixChannel((baseArgb >> 16) & 0xFF, (overlayArgb >> 16) & 0xFF, alpha);
        var g = MixChannel((baseArgb >> 8) & 0xFF, (overlayArgb >> 8) & 0xFF, alpha);
        var b = MixChannel(baseArgb & 0xFF, overlayArgb & 0xFF, alpha);
        var a = MixChannel((baseArgb >> 24) & 0xFF, (overlayArgb >> 24) & 0xFF, alpha);
        return (a << 24) | (r << 16) | (g << 8) | b;
    }

    public static uint WithAlpha(uint argb, double alpha)
    {
        var a = (uint)Math.Clamp((int)Math.Round(alpha * 255.0), 0, 255);
        return (a << 24) | (argb & 0x00FFFFFF);
    }

    private static uint MixChannel(uint baseChannel, uint overlayChannel, double alpha)
        => (uint)Math.Clamp((int)Math.Round(baseChannel * (1.0 - alpha) + overlayChannel * alpha), 0, 255);
}
