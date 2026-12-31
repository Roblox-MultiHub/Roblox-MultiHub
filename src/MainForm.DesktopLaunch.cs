using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RobloxMultiHub
{
    // Use the same 4-slot pages as the layout editor. Gaps never renumber
    // desktops and the left-hand search/selection does not affect a group.
    internal sealed class DesktopLaunchGroup
    {
        internal readonly int Number;
        internal readonly List<Account> Members = new List<Account>();
        internal int Missing;

        DesktopLaunchGroup(int number) { Number = number; }

        internal static List<DesktopLaunchGroup> Read(IList<string> slots, IEnumerable<Account> accounts)
        {
            var groups = new List<DesktopLaunchGroup>();
            var byId = new Dictionary<string, Account>(StringComparer.Ordinal);
            foreach (Account account in accounts)
                if (account != null && !String.IsNullOrEmpty(account.Id) && !byId.ContainsKey(account.Id))
                    byId.Add(account.Id, account);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int start = 0; start < slots.Count; start += DesktopGrid.Capacity)
            {
                var group = new DesktopLaunchGroup(DesktopGrid.Page(start) + 1);
                for (int i = start; i < Math.Min(start + DesktopGrid.Capacity, slots.Count); i++)
                {
                    string id = slots[i];
                    if (String.IsNullOrEmpty(id) || !seen.Add(id)) continue;
                    Account found;
                    if (byId.TryGetValue(id, out found)) group.Members.Add(found);
                    else group.Missing++;
                }
                if (group.Members.Count + group.Missing > 0) groups.Add(group);
            }
            return groups;
        }

        internal List<Account> Ready(HashSet<string> running)
        {
            return Members.Where(a => !running.Contains(a.Id)).ToList();
        }

        internal bool SameAs(DesktopLaunchGroup other)
        {
            return other != null && Number == other.Number && Missing == other.Missing &&
                   Members.SequenceEqual(other.Members);
        }

        public override string ToString()
        {
            return "Desktop " + Number + "   (" + Members.Count + (Members.Count == 1 ? " account)" : " accounts)");
        }
    }

    public partial class MainForm
    {
        DarkCombo cbLaunchDesktop;
        RoundButton btnLaunchDesktop, btnEditLaunchGroups;
        Label lblDesktopLaunchInfo;
        bool updatingDesktopPicker;
        int launchingDesktop;

        void BuildDesktopLaunch(PageBuilder p)
        {
            p.Section("Launch by desktop");
            cbLaunchDesktop = new DarkCombo { Width = 216, AccessibleName = "Saved desktop group" };
            cbLaunchDesktop.SelectedIndexChanged += delegate { if (!updatingDesktopPicker) UpdateDesktopLaunchInfo(); };
            btnLaunchDesktop = Ui.Btn("Launch desktop", 152, delegate { LaunchDesktopGroup(); }, "primary");
            btnEditLaunchGroups = Ui.Btn("Edit groups", 112, delegate {
                EditDesktopGroups();
                RefreshDesktopPicker();
            }, "");
            p.Opt("", "Launch only the assigned accounts in slot order, using the destination and options below. "
                + "Accounts already running in MultiHub are skipped. Your manual selection and filters stay unchanged.",
                cbLaunchDesktop, btnLaunchDesktop, btnEditLaunchGroups);
            lblDesktopLaunchInfo = Ui.Lbl("", "muted");
            lblDesktopLaunchInfo.AutoSize = false;
            lblDesktopLaunchInfo.UseMnemonic = false;
            lblDesktopLaunchInfo.AutoEllipsis = true;
            lblDesktopLaunchInfo.Size = new Size(PageW - PageBuilder.PadX * 2, 38);
            p.Add(lblDesktopLaunchInfo);
            RefreshDesktopPicker();
        }

        void RefreshDesktopPicker()
        {
            if (cbLaunchDesktop == null || cbLaunchDesktop.IsDisposed || updatingDesktopPicker) return;
            var groups = DesktopLaunchGroup.Read(Store.Settings.DesktopSlots, Store.Accounts);
            var current = cbLaunchDesktop.SelectedItem as DesktopLaunchGroup;
            bool same = groups.Count == cbLaunchDesktop.Items.Count && groups.Count > 0;
            for (int i = 0; same && i < groups.Count; i++)
                same = groups[i].SameAs(cbLaunchDesktop.Items[i] as DesktopLaunchGroup);
            if (groups.Count == 0 && cbLaunchDesktop.Items.Count == 1 && cbLaunchDesktop.Items[0] is string) same = true;
            if (!same)
            {
                updatingDesktopPicker = true;
                cbLaunchDesktop.BeginUpdate();
                try
                {
                    cbLaunchDesktop.Items.Clear();
                    foreach (var group in groups) cbLaunchDesktop.Items.Add(group);
                    if (groups.Count == 0)
                    {
                        cbLaunchDesktop.Items.Add("No desktop groups");
                        cbLaunchDesktop.SelectedIndex = 0;
                    }
                    else
                    {
                        int keep = current == null ? groups.FindIndex(g => g.Members.Count > 0)
                                                   : groups.FindIndex(g => g.Number == current.Number);
                        cbLaunchDesktop.SelectedIndex = current == null ? Math.Max(0, keep) : keep;
                    }
                }
                finally { cbLaunchDesktop.EndUpdate(); updatingDesktopPicker = false; }
            }
            UpdateDesktopLaunchInfo();
        }

        void UpdateDesktopLaunchInfo()
        {
            if (lblDesktopLaunchInfo == null || lblDesktopLaunchInfo.IsDisposed) return;
            var group = cbLaunchDesktop.SelectedItem as DesktopLaunchGroup;
            cbLaunchDesktop.Enabled = !launching && cbLaunchDesktop.Items.Count > 0 && cbLaunchDesktop.Items[0] is DesktopLaunchGroup;
            btnEditLaunchGroups.Enabled = !launching && !desktopEditorOpen;
            bool canStop = launchingDesktop > 0 && launchCts != null;
            btnLaunchDesktop.Text = canStop ? "Stop queue" : group == null ? "Launch desktop" : "Launch Desktop " + group.Number;
            btnLaunchDesktop.Enabled = canStop ? !launchCts.IsCancellationRequested
                : !launching && !watcherBusy && group != null && group.Members.Any(a => !runningIds.Contains(a.Id));
            string message;
            if (group == null)
                message = cbLaunchDesktop.Enabled ? "Choose a desktop to see its accounts." : "Use Edit groups to assign saved accounts before launch.";
            else
            {
                var ready = group.Ready(runningIds);
                int running = group.Members.Count - ready.Count;
                string counts = ready.Count + " ready";
                if (running > 0) counts += "   |   " + running + " already running";
                if (group.Missing > 0) counts += "   |   " + group.Missing + " unavailable";
                if (!Store.Settings.Layout.UseDesktopGrid) counts += "   |   Auto-arrange is off";
                if (watcherBusy && !launching) counts += "   |   Waiting for watcher";
                if (launchingDesktop > 0) counts = "Launching Desktop " + launchingDesktop + "   |   " + counts;
                var names = group.Members.Select(a => AppState.Name(a) + (runningIds.Contains(a.Id) ? " (running)" : ""));
                message = counts + Environment.NewLine + (group.Members.Count == 0
                    ? "Use Edit groups to replace unavailable accounts." : String.Join(", ", names));
            }
            if (lblDesktopLaunchInfo.Text != message)
            {
                lblDesktopLaunchInfo.Text = message;
                Ui.Tips.SetToolTip(lblDesktopLaunchInfo, message);
            }
        }

        void LaunchDesktopGroup()
        {
            if (launchingDesktop > 0 && launchCts != null) { StopLaunch(); UpdateDesktopLaunchInfo(); return; }
            if (launching || watcherBusy || desktopEditorOpen) return;
            var chosen = cbLaunchDesktop.SelectedItem as DesktopLaunchGroup;
            RebuildRunningIds();
            RefreshDesktopPicker();
            var group = cbLaunchDesktop.SelectedItem as DesktopLaunchGroup;
            if (chosen == null || !chosen.SameAs(group))
            {
                AddLog("Desktop assignments changed. Review the group before launching.");
                return;
            }
            List<Account> queue = group.Ready(runningIds);
            if (queue.Count == 0) { AddLog("No accounts to start on Desktop " + group.Number + "."); return; }
            AddLog("Desktop " + group.Number + " - queued " + GridCount(queue.Count, "account") + " in slot order.");
            StartLaunch(queue, group.Number);
        }

        bool StillQueuedForDesktop(Account account)
        {
            if (launchingDesktop == 0) return true;
            int index = Store.Settings.DesktopSlots.IndexOf(account.Id);
            if (!Store.Accounts.Contains(account) || index < 0 || DesktopGrid.Page(index) + 1 != launchingDesktop)
            {
                AddLog("Skipped an account that is no longer assigned to Desktop " + launchingDesktop + ".");
                return false;
            }
            if (!Launcher.Instances.Any(i => i.Account.Id == account.Id && Launcher.IsAlive(i.Pid))) return true;
            AddLog(AppState.Name(account) + " is already running. Skipped.");
            return false;
        }
    }
}
