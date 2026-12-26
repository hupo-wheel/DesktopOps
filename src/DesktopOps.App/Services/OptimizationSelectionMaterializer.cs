using DesktopOps.Infrastructure.Manifests.Debloat;
using DesktopOps.Infrastructure.Optimization;

namespace DesktopOps.App.Services;

/// <summary>生成配置/部署计划前，把未配置的系统优化选择物化为有效默认值并写回向导会话。</summary>
public static class OptimizationSelectionMaterializer
{
    /// <summary>确保会话中的去臃肿/目录优化选择已物化；返回是否发生了写回。</summary>
    /// <param name="session">向导会话。</param>
    /// <param name="baseDirectory">应用目录（含 manifests）。</param>
    /// <returns>有任意字段被写回时返回 true。</returns>
    public static bool EnsureMaterialized(WizardSession session, string baseDirectory)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        var root = Path.GetFullPath(baseDirectory);
        var optimization = session.Optimization;
        var changed = false;

        OptimizeDefaultsMap? defaults;
        try
        {
            defaults = OptimizeDefaultsMap.LoadDefault(root);
        }
        catch (OptimizeCatalogException)
        {
            defaults = null;
        }

        if (session.ImageOs?.IsWin7 != true)
        {
            var debloatDirectory = Path.Combine(root, "manifests", "debloat");
            if (optimization.Selection is null
                && !optimization.DebloatConfigured
                && Directory.Exists(debloatDirectory))
            {
                try
                {
                    var set = DebloatManifestLoader.Load(debloatDirectory);
                    optimization.Selection =
                        OptimizationDefaultSelectionResolver.BuildDefaultDebloatSelection(set, defaults);
                    changed = true;
                }
                catch (Exception exception) when (
                    exception is DebloatManifestException or IOException or UnauthorizedAccessException)
                {
                }
            }

            var optimizeDirectory = Path.Combine(root, "manifests", "optimize");
            if (optimization.CatalogSelection is null
                && !optimization.CatalogConfigured
                && Directory.Exists(optimizeDirectory))
            {
                try
                {
                    var catalogs = OptimizeCatalogLoader.LoadDirectory(optimizeDirectory).ToList();
                    var mergeMap = OptimizeMergeMap.LoadDefault(root);
                    var applicability = OptimizeApplicabilityMap.LoadDefault(root);
                    var taxonomy = OptimizeTaxonomyMap.LoadDefault(root);
                    optimization.CatalogSelection = OptimizationDefaultSelectionResolver.BuildDefaultCatalogSelection(
                        catalogs,
                        defaults,
                        mergeMap,
                        applicability,
                        taxonomy,
                        session.ImageOs);
                    changed = true;
                }
                catch (Exception exception) when (
                    exception is OptimizeCatalogException or IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        if (optimization.Selection is not null && !optimization.DebloatConfigured)
        {
            optimization.DebloatConfigured = true;
            changed = true;
        }

        if (optimization.Selection is not null
            && string.IsNullOrEmpty(optimization.AppxPolicyVersion))
        {
            optimization.AppxPolicyVersion = OptimizationState.CurrentAppxPolicyVersion;
            changed = true;
        }

        if (optimization.CatalogSelection is not null && !optimization.CatalogConfigured)
        {
            optimization.CatalogConfigured = true;
            changed = true;
        }

        return changed;
    }
}
