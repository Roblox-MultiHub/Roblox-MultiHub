using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace RobloxMultiHub
{
    internal interface IDesktopService
    {
        List<Guid> GetIds();
        Guid Create();
        Guid DesktopOf(IntPtr hwnd);
        void Move(IntPtr hwnd, Guid id);
    }

    // A sparse plan, in desktop order. Null entries in Windows are intentionally
    // empty. Only the opaque MultiHub account IDs in Reservations go to disk.
    internal sealed class DesktopPlan
    {
        internal readonly List<WinInfo> Windows = new List<WinInfo>();
        internal readonly List<string> Reservations;
        internal int Waiting
        {
            get { return Reservations.Where((id, i) => !string.IsNullOrEmpty(id) && Windows[i] == null).Count(); }
        }

        internal DesktopPlan(List<WinRow> rows, List<string> saved)
        {
            Reservations = new List<string>(saved);
            var seats = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < Reservations.Count; i++)
            {
                string key = Reservations[i];
                if (String.IsNullOrEmpty(key) || seats.ContainsKey(key)) Reservations[i] = "";
                else seats.Add(key, i);
                Windows.Add(null);
            }

            // First restore the account that owns each reserved slot. Prefer
            // its original window if the same account appears more than once.
            var assigned = new HashSet<WinRow>();
            foreach (WinRow r in rows.OrderByDescending(r => r.DesktopSlot >= 0 &&
                r.DesktopSlot < saved.Count && saved[r.DesktopSlot] == r.Info.AccountId))
            {
                int pos;
                if (String.IsNullOrEmpty(r.Info.AccountId) || !seats.TryGetValue(r.Info.AccountId, out pos)
                    || Windows[pos] != null) continue;
                r.DesktopSlot = pos;
                Windows[pos] = r.Info;
                assigned.Add(r);
            }

            // An unidentified client has only a temporary place. Keep it while
            // the window lives, even if another window disappears in front of it.
            foreach (WinRow r in rows)
            {
                if (assigned.Contains(r) || r.DesktopSlot < 0) continue;
                int pos = r.DesktopSlot;
                if (pos < Windows.Count && (Windows[pos] != null || Reservations[pos] != "")) continue;
                Put(r, pos, seats);
                assigned.Add(r);
            }
            int free = 0;
            foreach (WinRow r in rows)
            {
                if (assigned.Contains(r)) continue;
                while (free < Windows.Count && (Windows[free] != null || Reservations[free] != "")) free++;
                Put(r, free++, seats);
            }
            while (Reservations.Count > 0 && String.IsNullOrEmpty(Reservations[Reservations.Count-1]))
                Reservations.RemoveAt(Reservations.Count - 1);
            while (Windows.Count > Reservations.Count && Windows[Windows.Count-1] == null)
                Windows.RemoveAt(Windows.Count - 1);
        }

        void Put(WinRow row, int pos, Dictionary<string,int> seats)
        {
            while (Windows.Count <= pos) { Windows.Add(null); Reservations.Add(""); }
            row.DesktopSlot = pos;
            Windows[pos] = row.Info;
            string key = row.Info.AccountId;
            if (!String.IsNullOrEmpty(key) && !seats.ContainsKey(key))
            {
                Reservations[pos] = key;
                seats.Add(key, pos);
            }
        }
    }

    internal static class DesktopGrid
    {
        internal const int Capacity = 4;
        internal static int Required(int count) { return (count + Capacity - 1) / Capacity; }
        internal static int Page(int index) { return index / Capacity; }
        internal static int Slot(int index) { return index % Capacity; }

        // Always calculate four cells. A single window on the last desktop stays in
        // the upper left corner and does not move as the other three clients arrive.
        internal static List<Rectangle> Cells(Rectangle area, LayoutSettings settings)
        {
            LayoutSettings grid = new LayoutSettings {
                Mode = "Grid", Rows = 2, Cols = 2, StretchLast = false,
                Gap = settings.Gap, Margin = settings.Margin, Scale = settings.Scale
            };
            bool overlap;
            List<Rectangle> cells = WindowLayout.ComputeRects(Capacity, area, grid, 0, 0, out overlap);
            if (overlap || cells.Exists(c => c.Width < 120 || c.Height < 90))
                throw new InvalidOperationException("Cells are too small. Reduce the gap or margin, or increase the window scale.");
            return cells;
        }

        private static readonly Guid AllApp = new Guid("BB64D5B7-4DE3-4AB2-A87C-DB7601AEA7DC");
        private static readonly Guid AllWindow = new Guid("C2DDEA68-66F2-4CF9-8264-1BFD00FBBBAC");

        internal static int Distribute(IDesktopService desktops, IList<WinInfo> windows,
                                       Action<WinInfo> checkWindow)
        {
            int limit = windows.Count;
            while (limit > 0 && windows[limit-1] == null) limit--;
            if (limit == 0) return 0;
            List<Guid> ids = desktops.GetIds();
            if (ids.Count == 0 || ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Count)
                throw new InvalidOperationException("Windows returned an invalid desktop list.");

            // Check every client before creating a desktop. A window shown on all
            // desktops cannot occupy a single slot. Never change that Windows setting.
            HashSet<IntPtr> unique = new HashSet<IntPtr>();
            foreach (WinInfo w in windows)
            {
                if (w == null) continue;
                checkWindow(w);
                if (w.Hwnd == IntPtr.Zero || !unique.Add(w.Hwnd))
                    throw new InvalidOperationException("The window list changed. Refresh and try again.");
                Guid id = desktops.DesktopOf(w.Hwnd);
                if (id == AllApp || id == AllWindow)
                    throw new InvalidOperationException("Turn off 'Show on all desktops' for Roblox in Win+Tab.");
                if (!ids.Contains(id))
                    throw new InvalidOperationException("Windows has not assigned a desktop to a client yet.");
            }

            int created = 0;
            int needed = Required(limit);
            while (ids.Count < needed)
            {
                Guid added = desktops.Create();
                List<Guid> next = desktops.GetIds();
                if (added == Guid.Empty || ids.Contains(added) || next.Count != ids.Count + 1 ||
                    next[ids.Count] != added || !ids.SequenceEqual(next.Take(ids.Count)))
                    throw new InvalidOperationException("Desktop order changed during creation. Check Win+Tab.");
                ids = next;
                created++;
            }

            for (int i = 0; i < windows.Count; i++)
            {
                WinInfo w = windows[i];
                if (w == null) continue;
                checkWindow(w);
                Guid target = ids[Page(i)];
                if (desktops.DesktopOf(w.Hwnd) == target) continue;
                desktops.Move(w.Hwnd, target);
                if (desktops.DesktopOf(w.Hwnd) != target)
                    throw new InvalidOperationException("Windows did not confirm the move to Desktop " + (Page(i) + 1) + ".");
            }
            if (!desktops.GetIds().Take(needed).SequenceEqual(ids.Take(needed)))
                throw new InvalidOperationException("Desktop order changed. Try Arrange now again.");
            return created;
        }
    }
}
