using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Hajimi
{
    // One check at a time on the existing overlay. No scheduled task, service
    // or helper process is needed to look up releases.
    internal sealed class Updates : IDisposable
    {
        private readonly Preferences prefs;
        private readonly UpdateSchedule schedule;
        private readonly Func<CancellationToken, ReleaseInfo> lookup;
        private readonly Action<ReleaseInfo, CancellationToken, Action> install;
        private readonly bool installed;
        private CancellationTokenSource active;
        private bool automatic, downloading, completed, closed;
        private volatile bool applying;
        internal bool Busy { get { return active != null; } }
        internal string Message { get; private set; }
        internal string Button
        {
            get
            {
                if (completed) return "已安装新版";
                if (Busy) return applying ? "正在安装…" : downloading ? "正在下载…" : "正在检查…";
                if (installed && schedule.Offer != null && !schedule.Due(DateTime.UtcNow))
                    return "更新至 " + schedule.Offer.Tag;
                return "手动更新";
            }
        }

        internal Updates(string root, string data, Preferences prefs, Func<CancellationToken, ReleaseInfo> lookup = null)
            : this(data, prefs, UpdatePackage.ConfigDirectory(root) != null, lookup ?? ReleaseInfo.LatestRelease,
                (item, stop, applying) => UpdatePackage.Install(root, item, stop, applying))
        {
        }

        internal Updates(string data, Preferences prefs, bool installed,
            Func<CancellationToken, ReleaseInfo> lookup,
            Action<ReleaseInfo, CancellationToken, Action> install)
        {
            this.prefs = prefs;
            this.installed = installed;
            this.lookup = lookup;
            this.install = install;
            schedule = new UpdateSchedule(data);
        }

        internal bool CanStart { get { return !closed && !Busy && !completed; } }

        internal string TakeBubble()
        {
            if (!CanStart || !installed || !prefs.AutoCheckUpdates || prefs.SilentUpdates ||
                !schedule.NeedsBubble || schedule.Due(DateTime.UtcNow)) return null;
            schedule.Announce();
            return schedule.Offer.Tag;
        }

        internal void SettingsChanged()
        {
            if (automatic && Busy && !applying &&
                (!prefs.AutoCheckUpdates || (downloading && !prefs.SilentUpdates)))
                active.Cancel();
        }

        // A release can be repacked under the same tag. A menu action or bubble
        // click must confirm and verify the current asset, even after a restart.
        internal async Task Run(bool manual, Func<ReleaseInfo, bool> confirm)
        {
            if (!CanStart || (!manual && !prefs.AutoCheckUpdates)) return;
            Message = null;
            if (!installed)
            {
                if (manual) Message = "请先运行 install.cmd\n安装挂件";
                return;
            }
            var now = DateTime.UtcNow;
            bool check = manual || schedule.Due(now);
            if (!manual && !check && (!prefs.SilentUpdates || !schedule.CanInstallSilently)) return;
            automatic = !manual;
            using (var operation = new CancellationTokenSource())
            {
                active = operation;
                var stop = operation.Token;
                try
                {
                    if (check)
                    {
                        if (!schedule.Begin(prefs.AutoCheckUpdates, now, manual))
                            throw new IOException();
                        var result = await Task.Run(() => lookup(stop), stop);
                        stop.ThrowIfCancellationRequested();
                        schedule.Remember(result);
                    }
                    ReleaseInfo offer = schedule.Offer;
                    if (offer == null)
                    {
                        if (manual) Message = "已是最新版本\nv" + ReleaseInfo.Current;
                        return;
                    }
                    if (!manual && (!prefs.AutoCheckUpdates || !prefs.SilentUpdates ||
                        !schedule.CanInstallSilently)) return;

                    if (!schedule.MarkAttempted()) throw new IOException();
                    if (manual && !confirm(offer)) return;
                    stop.ThrowIfCancellationRequested();
                    downloading = true;
                    await Task.Run(() => install(offer, stop, () => {
                        stop.ThrowIfCancellationRequested();
                        applying = true;
                    }), stop);
                    completed = true;
                    if (manual) Message = "新版已安装\n如未加载请重开反重力";
                }
                catch (Exception ex)
                {
                    if (!stop.IsCancellationRequested && manual)
                        Message = ex is InvalidDataException ? "更新包校验失败\n已停止更新" :
                            applying ? "安装未完成\n请手动重试" :
                            downloading ? "下载失败\n请稍后重试" : "检查失败\n请稍后重试";
                }
                finally
                {
                    active = null;
                    downloading = applying = false;
                }
            }
        }

        public void Dispose()
        {
            closed = true;
            if (Busy && !applying) active.Cancel();
        }
    }
}
