using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RobloxMultiHub
{
    public partial class MainForm
    {
        CheckBox chkDesktopGrid;
        Label lblDesktopStatus;
        HashSet<string> desktopWindows;
        DateTime desktopDue = DateTime.MaxValue;
        int desktopAttempts;
        bool arrangingDesktops;
        bool desktopEditorOpen;

        void BuildDesktopControls(PageBuilder p, LayoutSettings layout)
        {
            p.Section("Virtual desktops");
            chkDesktopGrid = Ui.Chk("Auto-arrange 4 windows per desktop (2 x 2)", layout.UseDesktopGrid, null);
            p.Opt("", "Use Desktop 1, 2, 3 and so on in Win+Tab order. Use Assign accounts to choose positions before launch. "
                + "Each account keeps its slot when closed. Relaunch the account to fill its slot again. "
                + "MultiHub creates missing desktops, but never deletes them. Pinned and excluded windows stay outside the grid. "
                + "Turn this off to use the single-desktop layout controls below.", chkDesktopGrid);
            lblDesktopStatus = Ui.Lbl("", "muted");
            lblDesktopStatus.AutoSize = false;
            lblDesktopStatus.Size = new Size(525, 34);
            lblDesktopStatus.AutoEllipsis = true;
            lblDesktopStatus.TextAlign = ContentAlignment.MiddleLeft;
            p.Row(Ui.Btn("Assign accounts", 156, delegate { EditDesktopGroups(); }, "primary"),
                Ui.Btn("Arrange now", 118, delegate { ArrangeNow(); }, ""),
                Ui.Btn("Reset groups", 116, delegate { ResetDesktopGroups(); }, ""));
            p.Row(lblDesktopStatus);
        }

        bool SaveDesktopGroups(List<string> slots)
        {
            try { Store.SaveDesktopSlots(slots); }
            catch (Exception ex)
            {
                MessageBox.Show(Form.ActiveForm ?? this, "Could not save desktop groups. " + ex.Message,
                    "Desktop groups", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            foreach (WinRow row in winRows) row.DesktopSlot = -1;
            return true;
        }

        void EditDesktopGroups()
        {
            if (desktopEditorOpen || arrangingDesktops) return;
            desktopEditorOpen = true;
            try
            {
                using (var editor = new DesktopAssignmentEditor(Store.Accounts, Store.Settings.DesktopSlots, SaveDesktopGroups))
                    if (!editor.Show(this)) return;
            }
            finally { desktopEditorOpen = false; }
            RequestDesktopLayout();
            RefreshWindowList();
            previewPanel.Invalidate();
            DesktopStatus(Store.Settings.Layout.UseDesktopGrid
                ? "Positions saved. Open clients will use the new layout."
                : "Positions saved. Enable Auto-arrange to use these groups.", false);
        }

        void DesktopStatus(string message, bool warning)
        {
            lblDesktopStatus.ForeColor = warning ? Theme.Warn : Theme.Muted;
            lblDesktopStatus.Text = message;
            Ui.Tips.SetToolTip(lblDesktopStatus, message);
        }

        List<WinRow> DesktopTiles()
        {
            return winRows.Where(r => r.Info.HasWindow && r.Include && !r.Pin.HasValue).ToList();
        }

        DesktopPlan PlanDesktops()
        {
            return new DesktopPlan(DesktopTiles(), Store.Settings.DesktopSlots);
        }

        void ResetDesktopGroups()
        {
            if (MessageBox.Show(this, "Clear all reserved desktop slots and regroup the open windows in list order? "
                + "No accounts or desktops will be deleted.", "Reset desktop groups",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (!SaveDesktopGroups(new List<string>())) return;
            if (Store.Settings.Layout.UseDesktopGrid) ArrangeDesktops(false);
            else RefreshWindowList();
        }

        static string GridCount(int n, string noun)
        {
            return n + " " + noun + (n == 1 ? "" : "s");
        }

        void RequestDesktopLayout()
        {
            if (Store.Settings.Layout.UseDesktopGrid)
            {
                autoArmed = false;
                changeSince = DateTime.MinValue;
            }
            desktopWindows = null;
            desktopDue = DateTime.MaxValue;
            desktopAttempts = 0;
            lastWinSig = "";
            if (Store.Settings.Layout.UseDesktopGrid)
                DesktopStatus("Automatic layout is on. Waiting for Roblox windows.", false);
        }

        static HashSet<string> DesktopHandles(IEnumerable<WinInfo> windows)
        {
            // A client window can arrive before the launcher has matched it to
            // an account. Re-evaluate when just the account changes, too.
            return new HashSet<string>(windows.Where(w => w.HasWindow)
                .Select(w => w.Pid + "/" + w.Hwnd.ToInt64() + "/" + w.AccountId));
        }

        // The existing one-second timer runs on the STA that owns the form.
        // Schedule work on startup and on changes, never on every timer tick.
        void DesktopAutoTick()
        {
            if (arrangingDesktops || desktopEditorOpen) return;
            HashSet<string> current = DesktopHandles(WindowLayout.FindRobloxWindows());
            DateTime now = DateTime.UtcNow;
            if (desktopWindows == null || !current.SetEquals(desktopWindows))
            {
                desktopWindows = current;
                desktopAttempts = 0;
                if (current.Count == 0)
                {
                    desktopDue = DateTime.MaxValue;
                    int held = Store.Settings.DesktopSlots.Count(id => !string.IsNullOrEmpty(id));
                    DesktopStatus(held == 0 ? "Ready. New desktops are created automatically when needed."
                        : GridCount(held, "slot") + " reserved. Accounts will use their assigned positions at launch.", false);
                    return;
                }
                int delay = Math.Max(300, Math.Min(20000, Store.Settings.Layout.AutoCaptureDelayMs));
                desktopDue = now.AddMilliseconds(delay);
                DesktopStatus("Waiting for " + GridCount(current.Count, "Roblox window") + " to settle...", false);
            }
            if (now >= desktopDue) ArrangeDesktops(true);
        }

        static void CheckDesktopWindow(WinInfo w)
        {
            uint pid;
            if (!w.HasWindow || Native.GetWindowThreadProcessId(w.Hwnd, out pid) == 0 || pid != (uint)w.Pid)
                throw new InvalidOperationException("A Roblox window closed or changed during layout.");
        }

        void ArrangeDesktops(bool automatic)
        {
            if (arrangingDesktops || desktopEditorOpen) return;
            arrangingDesktops = true;
            desktopDue = DateTime.MaxValue;
            if (!automatic) desktopAttempts = 0;
            try
            {
                RefreshWindowList();
                desktopWindows = DesktopHandles(winRows.Select(r => r.Info));
                DesktopPlan plan = PlanDesktops();
                var tile = plan.Windows;
                int live = tile.Count(w => w != null);
                if ((Launcher.IdentifyingClient || RobloxVersions.Launching) && tile.Any(w => w != null && string.IsNullOrEmpty(w.AccountId)))
                {
                    desktopDue = DateTime.UtcNow.AddSeconds(1);
                    DesktopStatus("Waiting for MultiHub to identify the new client...", false);
                    return;
                }
                if (!plan.Reservations.SequenceEqual(Store.Settings.DesktopSlots))
                {
                    Store.SaveDesktopSlots(plan.Reservations);
                }
                List<WinRow> pinned = winRows.Where(r => r.Info.HasWindow && r.Pin.HasValue).ToList();
                LayoutSettings settings = Store.Settings.Layout;
                MonitorDesc mon = CurrentMonitor();
                Rectangle area = settings.UseWorkArea ? mon.Work : mon.Bounds;
                int created = 0;
                int resized = 0;
                if (live > 0)
                {
                    List<Rectangle> cells = DesktopGrid.Cells(area, settings);
                    using (WindowsDesktops service = new WindowsDesktops())
                        created = DesktopGrid.Distribute(service, tile, CheckDesktopWindow);

                    using (new DpiScope())
                    {
                        for (int i = 0; i < tile.Count; i++)
                        {
                            WinInfo w = tile[i];
                            if (w == null) continue;
                            CheckDesktopWindow(w);
                            Rectangle target = cells[DesktopGrid.Slot(i)];
                            Rectangle actual = WindowLayout.Place(w, target, settings, false, true);
                            if (Math.Abs(actual.Width - target.Width) > 3 || Math.Abs(actual.Height - target.Height) > 3 ||
                                Math.Abs(actual.Left - target.Left) > 3 || Math.Abs(actual.Top - target.Top) > 3)
                                resized++;
                            if (settings.LabelTitles && !string.IsNullOrEmpty(w.Account))
                                WindowLayout.SetTitle(w.Hwnd, "Roblox - " + w.Account);
                        }
                    }
                }
                using (new DpiScope())
                    foreach (WinRow row in pinned)
                    {
                        CheckDesktopWindow(row.Info);
                        WindowLayout.Place(row.Info, row.Pin.Value, settings, false, true);
                    }
                if (resized > 0)
                    throw new InvalidOperationException(GridCount(resized, "window") + " did not fit. Exit full screen or try removing window borders.");
                int occupied = tile.Select((w, i) => w == null ? -1 : DesktopGrid.Page(i)).Where(i => i >= 0).Distinct().Count();
                string result = live == 0 ? "No open windows in the grid."
                    : GridCount(live, "window") + " on " + GridCount(occupied, "desktop") + ".";
                if (plan.Waiting > 0) result += " " + GridCount(plan.Waiting, "slot") + " reserved.";
                if (created > 0) result += " Created " + GridCount(created, "desktop") + ".";
                DesktopStatus(result, false);
                AddLog("Virtual desktops: " + result);
                desktopAttempts = 0;
                RefreshWindowList();
            }
            catch (Exception ex)
            {
                // Explorer may still be registering a newly opened window. Each retry
                // reads the live desktop list, so it will reuse any desktop just made.
                bool retry = automatic && !(ex is PlatformNotSupportedException) && ++desktopAttempts <= 2;
                if (retry) desktopDue = DateTime.UtcNow.AddSeconds(3 * desktopAttempts);
                DesktopStatus((retry ? "Retrying. " : "Layout paused. ") + ex.Message, true);
                AddLog("Virtual desktops: " + ex.Message + (retry ? " Retrying." : " Use Arrange now to retry."));
            }
            finally { arrangingDesktops = false; }
        }

        // Show the first three desktops in Task View order. The table below lists
        // every planned desktop/slot, including pages beyond the preview.
        void PaintDesktopGrid(Graphics g, MonitorDesc mon, LayoutSettings settings)
        {
            DesktopPlan plan = PlanDesktops();
            List<WinInfo> tiles = plan.Windows;
            bool example = tiles.Count == 0;
            int pages = Math.Max(1, DesktopGrid.Required(tiles.Count));
            int shown = Math.Min(3, pages);
            Rectangle area = settings.UseWorkArea ? mon.Work : mon.Bounds;
            List<Rectangle> cells;
            try { cells = DesktopGrid.Cells(area, settings); }
            catch (InvalidOperationException ex)
            {
                TextRenderer.DrawText(g, ex.Message, Theme.Base, previewPanel.ClientRectangle, Theme.Warn,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            int width = previewPanel.ClientSize.Width, height = previewPanel.ClientSize.Height;
            if (width < 100 || height < 90) return;
            int stride = (width - 12) / shown;
            double scale = Math.Min((stride - 14.0) / area.Width, (height - 66.0) / area.Height);
            const TextFormatFlags text = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            var accountNames = Store.Accounts.Where(a => !String.IsNullOrEmpty(a.Id))
                .GroupBy(a => a.Id).ToDictionary(group => group.Key, group => AppState.Name(group.First()));
            using (Brush used = new SolidBrush(Color.FromArgb(110, Theme.Accent)))
            using (Brush empty = new SolidBrush(Theme.Panel2))
            using (Pen border = new Pen(Theme.Border))
            using (Pen active = new Pen(Theme.Accent))
            for (int page = 0; page < shown; page++)
            {
                int x = 6 + page * stride;
                int left = x + (stride - (int)(area.Width * scale)) / 2;
                int top = 30 + (height - 62 - (int)(area.Height * scale)) / 2;
                TextRenderer.DrawText(g, "Desktop " + (page + 1), Theme.Bold,
                    new Rectangle(x, 4, stride, 24), Theme.Text, text);
                for (int slot = 0; slot < DesktopGrid.Capacity; slot++)
                {
                    int index = page * DesktopGrid.Capacity + slot;
                    bool present = example || (index < tiles.Count && tiles[index] != null);
                    bool waiting = !present && index < plan.Reservations.Count && !string.IsNullOrEmpty(plan.Reservations[index]);
                    Rectangle c = cells[slot];
                    Rectangle r = new Rectangle(left + (int)((c.Left - area.Left) * scale), top + (int)((c.Top - area.Top) * scale),
                        Math.Max(4, (int)(c.Width * scale) - 3), Math.Max(4, (int)(c.Height * scale) - 3));
                    using (var path = Shapes.Round(r, Math.Min(5, Math.Min(r.Height, r.Width) / 2)))
                    {
                        g.FillPath(present ? used : empty, path);
                        g.DrawPath(present || waiting ? active : border, path);
                    }
                    string label = present ? (index + 1).ToString() : (waiting ? "Reserved" : "");
                    if (present && !example && r.Width >= 90) label += "  " + tiles[index].Account;
                    string name;
                    if (waiting && accountNames.TryGetValue(plan.Reservations[index], out name))
                        label = name;
                    if (r.Height > 14) TextRenderer.DrawText(g, label, Theme.Small, r, waiting ? Theme.Muted : Theme.Text, text);
                }
            }
            string summary = example ? "Example  |  4 windows per virtual desktop"
                : GridCount(tiles.Count(w => w != null), "window") + "  |  " + GridCount(pages, "desktop");
            if (plan.Waiting > 0) summary += "  |  " + plan.Waiting + " reserved";
            if (pages > shown) summary += "  |  +" + (pages - shown) + " more in the list";
            TextRenderer.DrawText(g, summary, Theme.Small, new Rectangle(4, height - 28, width - 8, 24), Theme.Muted, text);
        }
    }
}
