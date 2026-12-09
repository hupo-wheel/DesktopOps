namespace DesktopOps.Core.Execution;

/// <summary>步骤进度。</summary>
/// <param name="StepId">步骤标识。</param>
/// <param name="Percent">完成百分比（0-100）。</param>
/// <param name="Message">进度说明（可选）。</param>
public sealed record StepProgress(string StepId, double Percent, string? Message = null);
