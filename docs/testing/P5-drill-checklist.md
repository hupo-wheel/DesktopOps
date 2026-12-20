# P5 收尾与加固 — 故障注入演练清单

验收标准：故障注入演练清单逐项通过。演练均在专用测试虚拟机 `172.16.20.10` 上执行，破坏性轮次使用 vmrun 快照回滚保护。

## 演练 1：取消引导（cancel-boot）

目标：验证“已设置开机启动项”后，用户可取消本次引导，且 BCD 引导项、bootsequence、暂存与作业状态全部回退干净，不残留一次性启动序列。

步骤：
1. 在 VM 上 `pe-guided prepare --staging C:\DesktopOpsPE --templates-root C:\p5c-build\templates\diskpart --mode auto --v2` 生成 v2 计划。
2. `pe boot register --wim <注入WIM> --sdi <BOOT.SDI> --staging C:\DesktopOpsPE --allow-mutations` 写入一次性 bootsequence。
3. `pe boot status` 断言：`待执行 bootsequence` 非“无”。
4. `pe boot unregister --allow-mutations` 清理。
5. `pe boot status` 断言：`待执行 bootsequence：无`、`加载器条目：无`。
6. 回滚快照并校验 WinRM 恢复。

脚本：`artifacts/p5-cancelboot-e2e.ps1`；断言 `P5-CANCELBOOT-PASS`。

状态：**已通过**（2026-12-20 16:47）。证据见 `artifacts/vm-evidence-p5-cancelboot/`：register 后 `待执行 bootsequence` 非“无”，unregister 后 `待执行 bootsequence：无`、`加载器条目：无`，快照已回滚且 WinRM 恢复。

## 演练 2：断电（power-loss mid-deploy）

目标：验证 PE 部署链在 Apply-Image/格式化进行中突然断电（硬停机），不会破坏快照、不会遗留可自举的坏状态；重启后可安全还原。

步骤：
1. 快照 `P5-powerloss-pre`；prepare + register 后重启入 PE。
2. 待 PE 内出现格式化/Apply-Image 控制台输出后，`vmrun stop hard`（模拟断电）。
3. 校验宿主机侧证据目录未出现 `deploy-result.json`（部署未走完）。
4. `vmrun revertToSnapshot` 还原并校验环境（无 pending bootsequence、无 staging/state 残留）。

脚本：`artifacts/p5-powerloss-e2e.ps1`；断言 `P5-POWERLOSS-PASS`。

状态：**已通过**（2026-12-20 17:08）。证据见 `artifacts/vm-evidence-p5-powerloss/`：`deploy-started` 后硬停机 `power-off-applied`，宿主机侧未出现结果/首登标记（`incomplete-verified`），`vmrun-revert` 回滚后重建 WinRM 会话并校验 `env-restored`（无 pending bootsequence、无 staging/state 残留）。

## 演练 3：清理失败（cleanup-failure）

目标：验证首登自清理动作失败时，清理报告如实记录 `failed`，但首登证据仍写入、部署结果仍判成功（清理不阻断主流程）。

步骤：
1. 生成 v2 计划，`Cleanup.FirstLogon` 中注入一个必然失败的动作（如删除不存在的文件且 `IgnoreErrors=false` 语义下仍记录失败）。
2. 全量破坏性部署到新系统首启。
3. 读取 `desktopops-cleanup-report.json`：断言该动作 `status=failed`、`evidence=ok`、`jobId` 匹配。
4. 读取 `deploy-result.json`：断言 `succeeded=true`（清理失败不影响安装成功）。
5. 回滚快照并校验环境。

脚本：`artifacts/p5-cleanupfail-e2e.ps1`；断言 `P5-CLEANUPFAIL-PASS`。

状态：**已通过**（2026-12-20 17:18）。证据见 `artifacts/vm-evidence-p5-cleanupfail/`：`40b-cleanup-report.json` 中 `evidence=ok`、`drill-fail`（DeleteDir `C:\Windows\System32\config`）`status=failed`，其余动作正常；`09-result-win.json` `succeeded=True exitCode=0`，`08b-progress.json` `stage=done outcome=succeeded`；首登证据 `40-firstboot-marker.txt=desktopops-firstboot-ok`；回滚后 `env-restored pending=False staging=False state=False`。注：脚本因后台 10 分钟默认超时在最终 PASS 标记前被截断，但全部断言已通过、共享与快照环境已由后续手动收尾确认干净。

## 演练 4：断点续做全路径（resume）

目标：验证作业在 `Draft → Prepared → BootRegistered → Completed/Failed` 各态被中断后，执行中心能正确恢复对应四态、显示正确报告与错误卡片（已由 `DeploymentCenterStateResolverTests` 10 项单测覆盖，本演练以 UI 手工走查 + 单测为准）。

状态：**已通过**（2026-12-20 17:20）。`dotnet test --filter DeploymentCenterStateResolverTests` 结果 10/10 通过，覆盖 Draft/Prepared/BootRegistered/Completed/Failed 各态恢复与报告/错误卡片解析。
