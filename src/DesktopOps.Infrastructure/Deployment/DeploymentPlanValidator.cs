using DesktopOps.Core.Deployment;
using DesktopOps.Infrastructure.Pe.Guided;

namespace DesktopOps.Infrastructure.Deployment;

/// <summary>v2 计划校验阶段：Prepare 允许 auto 计划尚未 CNG 签名（最终确认时补签）；Final 要求执行就绪。</summary>
public enum DeploymentPlanValidationMode
{
    /// <summary>准备阶段：auto 允许缺少 bcdApproval（后续在最终确认/注册引导时签发）。</summary>
    Prepare,

    /// <summary>最终/执行阶段：auto 必须携带合法的 bcdApproval 签名授权信封。</summary>
    Final
}

/// <summary>闭环部署计划（v2）校验：结构性错误一律拒绝（fail-closed），并给出闭环就绪缺口清单。</summary>
public static class DeploymentPlanValidator
{
    /// <summary>校验计划结构（最终模式：auto 要求 bcdApproval 信封）；返回错误列表，为空表示通过。</summary>
    /// <param name="plan">计划。</param>
    /// <returns>错误列表。</returns>
    public static IReadOnlyList<string> Validate(DeploymentPlan plan)
        => Validate(plan, DeploymentPlanValidationMode.Final);

    /// <summary>按阶段校验计划结构；返回错误列表，为空表示通过。</summary>
    /// <param name="plan">计划。</param>
    /// <param name="mode">校验阶段。</param>
    /// <returns>错误列表。</returns>
    public static IReadOnlyList<string> Validate(DeploymentPlan plan, DeploymentPlanValidationMode mode)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var errors = new List<string>();

        if (plan.SchemaVersion != DeploymentPlan.CurrentSchemaVersion)
        {
            errors.Add("schemaVersion 必须为 " + DeploymentPlan.CurrentSchemaVersion + "。");
        }

        if (!string.Equals(plan.Kind, DeploymentPlan.PlanKind, StringComparison.Ordinal))
        {
            errors.Add("kind 必须为 " + DeploymentPlan.PlanKind + "。");
        }

        if (string.IsNullOrWhiteSpace(plan.JobId))
        {
            errors.Add("jobId 不能为空。");
        }

        // 复用 v1 字段校验（目标/分区/确认串/盘符/卷标等规则不变）；v2 的 BCD 授权信封单独按 v2 哈希/作业绑定校验。
        errors.AddRange(PeGuidedPlanValidator.Validate(plan.ToPeGuidedPlan(), validateBcdApproval: false));

        ValidateAuthorization(plan.Authorization, errors);
        ValidateBcdApproval(plan, mode, errors);
        ValidateImage(plan.Image, errors);
        ValidateUnattend(plan.Unattend, errors);
        ValidatePeCarrier(plan.PeCarrier, errors);
        ValidateStaging(plan.Staging, errors);
        ValidateBoot(plan.Boot, errors);
        ValidateCleanup(plan.Cleanup, errors);
        ValidateDriverFirstLogon(plan.DriverFirstLogon, errors);
        errors.AddRange(DeploymentPlanHasher.Verify(plan));

        return errors;
    }

    /// <summary>返回走一键闭环所缺失的节点名；空表示计划完整可闭环。</summary>
    /// <param name="plan">计划。</param>
    /// <returns>缺失节点名列表。</returns>
    public static IReadOnlyList<string> MissingForClosedLoop(DeploymentPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var missing = new List<string>();
        if (plan.Authorization is null)
        {
            missing.Add("authorization");
        }

        if (plan.Image is null)
        {
            missing.Add("image");
        }

        if (plan.Unattend is null)
        {
            missing.Add("unattend");
        }

        if (plan.PeCarrier is null)
        {
            missing.Add("peCarrier");
        }

        if (plan.Staging is null)
        {
            missing.Add("staging");
        }

        if (plan.Boot is null)
        {
            missing.Add("boot");
        }

        if (plan.Cleanup is null)
        {
            missing.Add("cleanup");
        }

        return missing;
    }

    private static void ValidateBcdApproval(
        DeploymentPlan plan,
        DeploymentPlanValidationMode mode,
        List<string> errors)
    {
        if (plan.BcdToken is not null)
        {
            errors.Add("字段 bcdToken 已废弃：请改用 bcdApproval（BCDSIG-v1 签名授权信封），旧静态口令不再接受。");
        }

        if (plan.BcdApproval is not null)
        {
            if (plan.Mode != DeploymentPlanMode.Auto)
            {
                errors.Add("仅 auto 模式允许在计划中固化 bcdApproval 签名授权信封（manual/probe 不得固化）。");
            }

            if (string.IsNullOrWhiteSpace(plan.BcdApproval.Token))
            {
                errors.Add("bcdApproval.token 不能为空。");
                return;
            }

            var parse = BcdApprovalEnvelope.Parse(plan.BcdApproval.Token);
            if (!parse.Valid)
            {
                errors.AddRange(parse.Errors.Select(error => "bcdApproval 非法：" + error));
                return;
            }

            var context = BcdApprovalPlanBinding.CreateV2Context(plan);
            errors.AddRange(BcdApprovalEnvelope.ValidateBinding(parse.Payload!, context)
                .Select(error => "bcdApproval 绑定校验失败：" + error));
            return;
        }

        if (plan.Mode == DeploymentPlanMode.Auto && mode == DeploymentPlanValidationMode.Final)
        {
            errors.Add("auto 模式计划缺少 bcdApproval 签名授权信封：请在最终确认时由 CNG 签名（或 CLI deploy bcd-authorize 签发）。");
        }
    }

    private static void ValidateAuthorization(DeploymentAuthorization? authorization, List<string> errors)
    {
        if (authorization is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(authorization.PlanSha256))
        {
            errors.Add("authorization.planSha256 不能为空。");
        }

        if (string.IsNullOrWhiteSpace(authorization.SingleUseNonce))
        {
            errors.Add("authorization.singleUseNonce 不能为空。");
        }
    }

    private static void ValidateImage(DeploymentImage? image, List<string> errors)
    {
        if (image is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(image.FileName))
        {
            errors.Add("image.fileName 不能为空。");
        }

        if (string.IsNullOrWhiteSpace(image.MediaRelativePath))
        {
            errors.Add("image.mediaRelativePath 不能为空。");
        }

        if (string.IsNullOrWhiteSpace(image.WimRelativePath))
        {
            errors.Add("image.wimRelativePath 不能为空。");
        }

        if (image.Sha256 is not null && !IsHexSha256(image.Sha256))
        {
            errors.Add("image.sha256 必须是 64 位十六进制。");
        }

        if (image.WimSha256 is not null && !IsHexSha256(image.WimSha256))
        {
            errors.Add("image.wimSha256 必须是 64 位十六进制。");
        }
    }

    private static void ValidateUnattend(DeploymentUnattend? unattend, List<string> errors)
    {
        if (unattend is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(unattend.RelativePath))
        {
            errors.Add("unattend.relativePath 不能为空。");
        }

        if (unattend.Sha256 is not null && !IsHexSha256(unattend.Sha256))
        {
            errors.Add("unattend.sha256 必须是 64 位十六进制。");
        }
    }

    private static void ValidatePeCarrier(DeploymentPeCarrier? carrier, List<string> errors)
    {
        if (carrier is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(carrier.WimFileName))
        {
            errors.Add("peCarrier.wimFileName 不能为空。");
        }

        if (string.IsNullOrWhiteSpace(carrier.HookStage))
        {
            errors.Add("peCarrier.hookStage 不能为空。");
        }

        if (carrier.WimSha256 is not null && !IsHexSha256(carrier.WimSha256))
        {
            errors.Add("peCarrier.wimSha256 必须是 64 位十六进制。");
        }

        if (carrier.SdiSha256 is not null && !IsHexSha256(carrier.SdiSha256))
        {
            errors.Add("peCarrier.sdiSha256 必须是 64 位十六进制。");
        }
    }

    private static void ValidateStaging(DeploymentStaging? staging, List<string> errors)
    {
        if (staging is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(staging.Directory))
        {
            errors.Add("staging.directory 不能为空。");
        }

        foreach (var file in staging.ExpectedFiles)
        {
            var relative = file.RelativePath?.Trim() ?? string.Empty;
            if (relative.Length == 0)
            {
                errors.Add("staging 期望文件 relativePath 不能为空。");
                continue;
            }

            if (Path.IsPathRooted(relative)
                || relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Any(segment => segment == ".."))
            {
                errors.Add("staging 期望文件路径非法：" + relative + "。");
            }

            if (file.SizeBytes < 0)
            {
                errors.Add("staging 期望文件 sizeBytes 不能为负数：" + relative + "。");
            }

            if (file.Sha256 is not null && !IsHexSha256(file.Sha256))
            {
                errors.Add("staging 期望文件 sha256 必须是 64 位十六进制：" + relative + "。");
            }
        }
    }

    private static void ValidateBoot(DeploymentBoot? boot, List<string> errors)
    {
        if (boot is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(boot.Description))
        {
            errors.Add("boot.description 不能为空。");
        }
    }

    private static void ValidateCleanup(DeploymentCleanup? cleanup, List<string> errors)
    {
        if (cleanup is null)
        {
            return;
        }

        foreach (var action in cleanup.FirstLogon)
        {
            if (string.IsNullOrWhiteSpace(action.Id))
            {
                errors.Add("cleanup 动作 id 不能为空。");
            }

            if (string.IsNullOrWhiteSpace(action.Target))
            {
                errors.Add("cleanup 动作 " + action.Id + " 的 target 不能为空。");
            }
        }
    }

    private static void ValidateDriverFirstLogon(DesktopOps.Core.Drivers.DeploymentDriverFirstLogon? drivers, List<string> errors)
    {
        if (drivers is null)
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in drivers.DriverDirsFirstLogon)
        {
            if (string.IsNullOrWhiteSpace(item.Directory))
            {
                errors.Add("driverFirstLogon.driverDirsFirstLogon 存在空目录路径。");
                continue;
            }

            if (!seen.Add(item.Directory))
            {
                errors.Add("driverFirstLogon.driverDirsFirstLogon 目录重复：" + item.Directory);
            }

            if (item.Locator is not null)
            {
                ValidatePathLocator(item.Locator, "driverFirstLogon.driverDirsFirstLogon[" + item.Directory + "].locator", errors);
            }
        }

        if (drivers.DecisionReportLocator is not null)
        {
            ValidatePathLocator(drivers.DecisionReportLocator, "driverFirstLogon.decisionReportLocator", errors);
        }
    }

    private static void ValidatePathLocator(DesktopOps.Core.Drivers.PathLocator locator, string field, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(locator.LiteralPath))
        {
            errors.Add(field + ".literalPath 不能为空。");
        }

        if (locator.VolumeSerial is not null && (locator.VolumeSerial.Length != 8 || !locator.VolumeSerial.All(char.IsAsciiHexDigit)))
        {
            errors.Add(field + ".volumeSerial 必须为 8 位十六进制卷序列号。");
        }

        if (locator.RelativePath is not null)
        {
            var relative = locator.RelativePath;
            if (Path.IsPathRooted(relative) || relative.Contains(':', StringComparison.Ordinal))
            {
                errors.Add(field + ".relativePath 必须为卷内相对路径（不含盘符）。");
            }
            else if (relative.Split('\\', '/').Any(segment => segment == ".."))
            {
                errors.Add(field + ".relativePath 不得包含 .. 越界段。");
            }
        }
    }

    private static bool IsHexSha256(string value)
        => value.Length == 64
            && value.All(character => char.IsAsciiHexDigit(character));
}
