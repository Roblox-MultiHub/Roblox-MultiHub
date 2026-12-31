using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RobloxMultiHub
{
    // A private draft. No account records or settings are modified while editing.
    internal sealed class DesktopAssignments
    {
        readonly List<string> slots = new List<string>();
        internal int Count { get { return slots.Count / DesktopGrid.Capacity; } }
        internal string this[int index] { get { return slots[index]; } }
        internal int IndexOf(string id) { return String.IsNullOrEmpty(id) ? -1 : slots.IndexOf(id); }

        internal DesktopAssignments(IEnumerable<string> saved, int accountCount)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in saved)
                slots.Add(!String.IsNullOrEmpty(id) && seen.Add(id) ? id : "");
            int pages = Math.Max(1, DesktopGrid.Required(Math.Max(accountCount, slots.Count)));
            while (slots.Count < pages * DesktopGrid.Capacity) slots.Add("");
        }

        internal void AddDesktop()
        {
            for (int i = 0; i < DesktopGrid.Capacity; i++) slots.Add("");
        }

        internal void ClearDesktop(int page)
        {
            for (int i = 0; i < DesktopGrid.Capacity; i++) slots[page * DesktopGrid.Capacity + i] = "";
        }

        internal int Assign(int index, string id)
        {
            int previous = IndexOf(id);
            if (previous >= 0) slots[previous] = slots[index];
            slots[index] = id ?? "";
            return previous;
        }

        internal List<string> Result()
        {
            // Preserve all interior gaps, even a whole empty desktop. Trailing
            // blank pages are just navigation in the editor, not real desktops.
            int last = slots.FindLastIndex(id => id.Length != 0);
            return slots.Take(last + 1).ToList();
        }
    }

    internal sealed class DesktopAssignmentEditor : IDisposable
    {
        readonly Form form;
        readonly DesktopAssignments draft;
        readonly Dictionary<string, string> names = new Dictionary<string, string>();
        readonly List<string> keys = new List<string>();
        readonly ListBox pages;
        readonly Label title, help, total;
        readonly DarkCombo[] picks = new DarkCombo[DesktopGrid.Capacity];
        readonly Label[] positions = new Label[DesktopGrid.Capacity];
        readonly Func<List<string>, bool> commit;
        bool filling;
        const int Capacity = DesktopGrid.Capacity;
        static readonly string[] Place = { "Top left", "Top right", "Bottom left", "Bottom right" };

        internal DesktopAssignmentEditor(IEnumerable<Account> accounts, List<string> saved, Func<List<string>, bool> save)
        {
            commit = save;
            foreach (Account a in accounts.OrderBy(a => AppState.Name(a), StringComparer.CurrentCultureIgnoreCase))
            {
                if (String.IsNullOrEmpty(a.Id) || names.ContainsKey(a.Id)) continue;
                string label = AppState.Name(a);
                if (!String.IsNullOrEmpty(a.Alias) && !String.IsNullOrEmpty(a.Username))
                    label += "  (@" + a.Username + ")";
                string unique = label;
                for (int n = 2; names.ContainsValue(unique); n++) unique = label + "  (" + n + ")";
                names.Add(a.Id, unique);
                keys.Add(a.Id);
            }
            draft = new DesktopAssignments(saved, keys.Count);
            form = Dialogs.Make("Roblox MultiHub - Desktop groups", 778, 462);
            form.SuspendLayout();
            Label heading = Dialogs.Put(form, Ui.Lbl("Assign accounts", ""), 22, 16);
            heading.Font = Theme.Big;
            Dialogs.Put(form, Ui.Lbl("Choose the desktop and position for each saved account. You can do this before launching Roblox.", "muted"), 24, 51);
            pages = Dialogs.Put(form, new ListBox {
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 36, Width = 178, Height = 252,
                BorderStyle = BorderStyle.None, IntegralHeight = false, BackColor = Theme.Panel,
                ForeColor = Theme.Text, Font = Theme.Base, AccessibleName = "Virtual desktops"
            }, 24, 88);
            pages.DrawItem += DrawPage;
            pages.SelectedIndexChanged += delegate { if (!filling) RefreshPage(""); };
            Dialogs.Put(form, Ui.Btn("+ Add desktop", 178, delegate {
                draft.AddDesktop();
                pages.Items.Add("Desktop " + draft.Count);
                pages.SelectedIndex = draft.Count - 1;
            }, ""), 24, 350);
            title = Dialogs.Put(form, Ui.Lbl("", ""), 224, 93);
            title.Font = Theme.CardName;
            Dialogs.Put(form, Ui.Btn("Clear desktop", 128, delegate {
                draft.ClearDesktop(pages.SelectedIndex);
                RefreshPage("Assignments cleared on this desktop. Save to apply.");
            }, ""), 625, 85);

            for (int i = 0; i < Capacity; i++)
            {
                int local = i;
                var card = new RoundPanel { Tag = "card", Radius = 11, Size = new Size(259, 94),
                    Location = new Point(224 + (i % 2) * 271, 132 + i / 2 * 106) };
                positions[i] = Ui.Lbl(Place[i], "");
                positions[i].Location = new Point(12, 13);
                positions[i].Font = Theme.Bold;
                card.Controls.Add(positions[i]);
                var box = new DarkCombo { Width = 233, DropDownWidth = 328, Location = new Point(13, 44),
                    MaxDropDownItems = 12, AccessibleName = Place[i] + " account" };
                picks[i] = box;
                box.SelectedIndexChanged += delegate {
                    if (!filling && box.SelectedItem != null) Pick(local, ((Option)box.SelectedItem).Id);
                };
                card.Controls.Add(box);
                form.Controls.Add(card);
            }
            help = Dialogs.Put(form, Ui.Lbl("", "muted"), 224, 347);
            help.AutoSize = false;
            help.Size = new Size(530, 42);
            help.UseMnemonic = false;
            Dialogs.Put(form, new Panel { Tag = "line", Size = new Size(730, 1) }, 24, 397);
            total = Dialogs.Put(form, Ui.Lbl("", "muted"), 24, 422);
            Button cancel = Dialogs.Put(form, Ui.Btn("Cancel", 100, null, ""), 530, 412);
            cancel.DialogResult = DialogResult.Cancel;
            form.CancelButton = cancel;
            Button ok = Dialogs.Put(form, Ui.Btn("Save", 114, delegate { Save(); }, "primary"), 640, 412);
            form.AcceptButton = ok;
            for (int i = 0; i < draft.Count; i++) pages.Items.Add("Desktop " + (i + 1));
            pages.SelectedIndex = 0;
            Theme.Apply(form);
            form.ResumeLayout(true);
        }

        sealed class Option
        {
            public readonly string Id;
            readonly string text;
            internal Option(string key, string label) { Id = key; text = label; }
            public override string ToString() { return text; }
        }

        void DrawPage(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= draft.Count) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var brush = new SolidBrush(selected ? Theme.Sel : Theme.Panel))
                e.Graphics.FillRectangle(brush, e.Bounds);
            if (selected)
                using (var brush = new SolidBrush(Theme.Accent))
                    e.Graphics.FillRectangle(brush, e.Bounds.Left, e.Bounds.Top, 3, e.Bounds.Height);
            int count = 0;
            for (int i = 0; i < Capacity; i++) if (draft[e.Index * Capacity + i].Length != 0) count++;
            Rectangle r = Rectangle.Inflate(e.Bounds, -10, 0);
            TextRenderer.DrawText(e.Graphics, pages.Items[e.Index].ToString(), selected ? Theme.Bold : Theme.Base,
                r, Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(e.Graphics, count + "/4", Theme.Small, r, selected ? Theme.Text : Theme.Muted,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        static string SlotLabel(int index)
        {
            return "D" + (DesktopGrid.Page(index) + 1) + " / " + (DesktopGrid.Slot(index) + 1);
        }

        void Pick(int local, string id)
        {
            int here = pages.SelectedIndex * Capacity + local;
            string old = draft[here];
            if (old == id) return;
            int other = draft.Assign(here, id);
            string message = "";
            if (other >= 0) message = old.Length == 0
                ? "Moved from " + SlotLabel(other) + " to " + SlotLabel(here) + ". Save to apply."
                : "Swapped " + SlotLabel(here) + " and " + SlotLabel(other) + ". Save to apply.";
            RefreshPage(message);
        }

        void RefreshPage(string message)
        {
            int page = pages.SelectedIndex;
            if (page < 0) return;
            filling = true;
            try
            {
                title.Text = "Desktop " + (page + 1);
                pages.Invalidate();
                var assigned = draft.Result();
                var lookup = new Dictionary<string, int>();
                for (int i = 0; i < assigned.Count; i++) if (assigned[i].Length != 0) lookup[assigned[i]] = i;
                for (int slot = 0; slot < Capacity; slot++)
                {
                    int index = page * Capacity + slot;
                    string current = draft[index];
                    positions[slot].Text = (slot + 1) + "    " + Place[slot];
                    DarkCombo box = picks[slot];
                    box.BeginUpdate();
                    try
                    {
                        box.Items.Clear();
                        box.Items.Add(new Option("", "Empty (auto-fill)"));
                        int select = 0;
                        foreach (string key in keys)
                        {
                            int at;
                            string suffix = lookup.TryGetValue(key, out at) && at != index ? "   [" + SlotLabel(at) + "]" : "";
                            int option = box.Items.Add(new Option(key, names[key] + suffix));
                            if (current == key) select = option;
                        }
                        if (current.Length != 0 && !names.ContainsKey(current))
                            select = box.Items.Add(new Option(current, "Unavailable account"));
                        box.SelectedIndex = select;
                        box.AccessibleDescription = box.Text;
                    }
                    finally { box.EndUpdate(); }
                }
                help.Text = message.Length != 0 ? message :
                    (keys.Count == 0 ? "Add a saved account to MultiHub first." :
                     "Choosing an assigned account swaps positions. Unassigned accounts can use empty slots when launched.");
                total.Text = lookup.Keys.Count(names.ContainsKey) + " of " + keys.Count + " accounts assigned";
            }
            finally { filling = false; }
        }

        void Save()
        {
            if (commit(draft.Result())) form.DialogResult = DialogResult.OK;
        }
        internal bool Show(IWin32Window owner) { return form.ShowDialog(owner) == DialogResult.OK; }
        public void Dispose() { form.Dispose(); }
    }
}
