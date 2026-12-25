using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using QingJing.Core;

namespace QingJing.Tests
{
    /// <summary>轻量性实测辅助工具：执行一次普通模式内存释放并输出指标（只读统计，不结束任何用户进程）。</summary>
    internal static class MemoryProbe
    {
        private static int Main()
        {
            try
            {
                MemoryReleaser r = new MemoryReleaser();
                MemoryPlan plan = r.BuildPlan(new List<string>());
                Console.WriteLine("plan_candidates=" + plan.CandidateCount
                    + ";plan_ws_mb=" + Math.Round(plan.CandidateWorkingSetBytes / 1048576.0, 1)
                    + ";plan_est_mb=" + Math.Round(plan.EstimatedBytes / 1048576.0, 1)
                    + ";protected_fg=" + plan.ForegroundProtected
                    + ";protected_window=" + plan.VisibleWindowProtected
                    + ";protected_critical=" + plan.CriticalProtected
                    + ";protected_list=" + plan.WhitelistProtected
                    + ";inaccessible=" + plan.Inaccessible);
                ProcessStartInfo psi = new ProcessStartInfo("ping.exe", "-n 15 127.0.0.1");
                psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardOutput = true;
                Process child = Process.Start(psi);
                Thread.Sleep(300);
                MemoryReleaseResult res = r.Release(false, new List<string> { "cs2.exe" });
                MemoryReleaser.TrimSelfWorkingSet();
                Console.WriteLine("before_avail_mb=" + Math.Round(res.Before.AvailableBytes / 1048576.0, 1)
                    + ";after_avail_mb=" + Math.Round(res.After.AvailableBytes / 1048576.0, 1)
                    + ";before_used_pct=" + Math.Round(res.Before.UsedPercent, 1)
                    + ";after_used_pct=" + Math.Round(res.After.UsedPercent, 1)
                    + ";freed_mb=" + Math.Round(res.FreedBytes / 1048576.0, 1)
                    + ";trimmed=" + res.TrimmedProcesses
                    + ";skipped=" + res.SkippedProcesses
                    + ";child_alive=" + (!child.HasExited)
                    + ";elevated=" + MemoryReleaser.IsElevated()
                    + ";self_ws_mb=" + Math.Round(Process.GetCurrentProcess().WorkingSet64 / 1048576.0, 1));
                try { if (!child.HasExited) child.Kill(); } catch { }
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("probe_error=" + ex.GetType().Name + ": " + ex.Message);
                return 1;
            }
        }
    }
}