// Run tests\RunGridTests.bat from Windows. All test accounts and desktops are synthetic.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using RobloxMultiHub;

internal static class GridTests
{
    static int checks, batches, expectedErrors;
    static void Assert(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        checks++;
    }
    static void Reject(string name, Action run)
    {
        try { run(); }
        catch (InvalidOperationException) { expectedErrors++; return; }
        throw new Exception("Expected failure: " + name);
    }
    static Guid Id(int number) { return new Guid(number, 0, 0, new byte[8]); }

    sealed class Fake : IDesktopService
    {
        public List<Guid> ids = new List<Guid>();
        public Dictionary<IntPtr, Guid> at = new Dictionary<IntPtr, Guid>();
        public int moves, creates, reads;
        public bool ignoreMove, reorderAfterMove;
        public Func<Guid> alternateCreate;
        public Fake(int existing)
        {
            for (int i = 1; i <= existing; ++i) ids.Add(Id(i));
        }
        public List<Guid> GetIds() { reads++; return ids.ToList(); }
        public Guid Create()
        {
            creates++;
            if (alternateCreate != null) return alternateCreate();
            Guid next = Id(ids.Count + 1);
            ids.Add(next);
            return next;
        }
        public Guid DesktopOf(IntPtr h) { return at[h]; }
        public void Move(IntPtr h, Guid target)
        {
            Assert(ids.Contains(target), "Moved to missing desktop");
            Assert(at[h] != target, "Moved a window redundantly");
            moves++;
            if (ignoreMove) return;
            at[h] = target;
            if (reorderAfterMove) { ids.Reverse(); reorderAfterMove = false; }
        }
        public List<WinInfo> Windows(int n)
        {
            var list = new List<WinInfo>();
            for (int i = 0; i < n; i++)
            {
                IntPtr h = new IntPtr(2000 - i);
                if (!at.ContainsKey(h)) at[h] = Id(1);
                list.Add(new WinInfo { Hwnd = h, Pid = 3000 - i, HasWindow = true });
            }
            return list;
        }
    }

    static void CheckWindow(WinInfo w)
    {
        if (!w.HasWindow) throw new InvalidOperationException("Stale window");
    }
    static void Batch(Fake d, List<WinInfo> windows)
    {
        int n = windows.Count, needed = (int)Math.Ceiling(n / 4.0);
        int before = d.ids.Count, creates = d.creates, moves = d.moves, reads = d.reads;
        var previous = d.ids.ToList();
        Assert(DesktopGrid.Required(n) == needed, "Wrong page count for " + n);
        int added = DesktopGrid.Distribute(d, windows, CheckWindow);
        Assert(added == Math.Max(0, needed - before), "Wrong added count for " + n);
        Assert(added == d.creates - creates, "Wrong reported count");
        Assert(d.ids.Count == Math.Max(before, needed), "Deleted or overallocated desktops");
        Assert(d.ids.Take(before).SequenceEqual(previous), "Desktop order changed");
        for (int i = 0; i < n; ++i)
        {
            Assert(DesktopGrid.Page(i) == i / 4, "Wrong page index");
            Assert(DesktopGrid.Slot(i) == i % 4, "Wrong cell index");
            Assert(d.at[windows[i].Hwnd] == d.ids[i/4], "Wrong desktop for window " + (i+1));
        }
        if (n == 0) Assert(d.reads == reads && d.moves == moves, "Empty batch touched desktops");
        moves = d.moves;
        Assert(DesktopGrid.Distribute(d, windows, CheckWindow) == 0 && d.moves == moves,
               "Repeated layout should be a no-op");
        batches++;
    }
    static void Grouping()
    {
        foreach (int existing in new int[] { 1, 2, 3, 6 })
        {
            for (int n = 0; n <= 17; ++n)
            {
                Fake f = new Fake(existing);
                Batch(f, f.Windows(n));
            }
        }
        Fake change = new Fake(1);
        foreach (int n in new int[] { 0, 1, 4, 5, 8, 9, 12, 13, 12, 9, 8, 5, 4, 1, 0, 13 })
            Batch(change, change.Windows(n));
        Assert(change.creates == 3, "Declining count should preserve desktops for reuse");
        var list = change.Windows(13);
        list.RemoveAt(1);
        Batch(change, list);
        list.Reverse();
        Batch(change, list);
        Batch(change, change.Windows(13));
    }
    static void InvalidInputs()
    {
        for (int i = 0; i < 9; ++i)
        {
            Fake f = new Fake(1);
            var list = f.Windows(5);
            switch (i)
            {
                case 0: f.ids.Clear(); break;
                case 1: f.ids.Add(Guid.Empty); break;
                case 2: f.ids.Add(Id(1)); break;
                case 3: list[4].Hwnd = list[0].Hwnd; break;
                case 4: list[4].Hwnd = IntPtr.Zero; break;
                case 5: list[4].HasWindow = false; break;
                case 6: f.at[list[4].Hwnd] = Id(99); break;
                case 7: f.at[list[4].Hwnd] = new Guid("BB64D5B7-4DE3-4AB2-A87C-DB7601AEA7DC"); break;
                case 8: f.at[list[4].Hwnd] = new Guid("C2DDEA68-66F2-4CF9-8264-1BFD00FBBBAC"); break;
            }
            Reject("preflight " + i, () => DesktopGrid.Distribute(f, list, CheckWindow));
            Assert(f.creates == 0 && f.moves == 0, "Mutated during preflight failure");
        }
        for (int i = 0; i < 5; ++i)
        {
            Fake f = new Fake(2);
            var list = f.Windows(9);
            f.alternateCreate = delegate {
                switch (i)
                {
                    case 0: return Guid.Empty;
                    case 1: return Id(1);
                    case 2: return Id(3);
                    case 3: f.ids.Insert(0, Id(3)); return Id(3);
                    default: f.ids.Reverse(); f.ids.Add(Id(3)); return Id(3);
                }
            };
            Reject("create " + i, () => DesktopGrid.Distribute(f, list, CheckWindow));
            Assert(f.moves == 0, "Moved windows after inconsistent desktop creation");
        }
        Fake d = new Fake(2);
        d.ignoreMove = true;
        Reject("unconfirmed move", () => DesktopGrid.Distribute(d, d.Windows(5), CheckWindow));
        d.ignoreMove = false;
        d.reorderAfterMove = true;
        Reject("external reorder", () => DesktopGrid.Distribute(d, d.Windows(5), CheckWindow));
    }

    static void Geometry()
    {
        LayoutSettings s = new LayoutSettings { Mode = "FixedSize", Rows = 7, Cols = 3,
            StretchLast = true, MinW = 1600, MinH = 900 };
        var cells = DesktopGrid.Cells(new Rectangle(0, 0, 1920, 1080), s);
        Assert(cells.Count == 4, "Wrong number of cells");
        for (int i = 0; i < 4; ++i)
            Assert(cells[i] == new Rectangle(i % 2 * 960, i / 2 * 540, 960, 540), "Wrong geometry");
        Assert(s.Mode == "FixedSize" && s.Rows == 7 && s.Cols == 3 && s.StretchLast && s.MinW == 1600,
               "Source settings changed");
        cells = DesktopGrid.Cells(new Rectangle(-1366, 35, 1366, 727), s);
        Assert(cells[0].Left == -1366 && cells[0].Top == 35 &&
               cells[3].Right == 0 && cells[3].Bottom == 762, "Wrong work area edges");
        Assert(cells[0].Bottom == cells[2].Top && cells[0].Right == cells[1].Left &&
               cells.Sum(c => c.Width*c.Height) == 1366 * 727, "Odd dimensions left holes");
        s.Margin = 10; s.Gap = 20; s.Scale = 50;
        cells = DesktopGrid.Cells(new Rectangle(0, 0, 1640, 1240), s);
        for (int i = 0; i < 4; ++i)
            Assert(cells[i] == new Rectangle(210 + i % 2 * 820, 160 + i / 2 * 620, 400, 300),
                   "Gap, margin or scale ignored");
        s = new LayoutSettings();
        Assert(DesktopGrid.Cells(new Rectangle(0, 0, 240, 180), s).Count == 4, "Minimum cell size");
        Reject("too narrow", () => DesktopGrid.Cells(new Rectangle(0, 0, 239, 180), s));
        Reject("too short", () => DesktopGrid.Cells(new Rectangle(0, 0, 240, 179), s));
        s.Gap = 1000;
        Reject("overlap", () => DesktopGrid.Cells(new Rectangle(0, 0, 800, 640), s));
    }
    static void Reservations()
    {
        Fake fake = new Fake(1);
        List<WinRow> all = fake.Windows(14).Select((w,i) => {
            w.AccountId = "internal-" + i;
            w.Account = "same alias";
            return new WinRow { Info = w };
        }).ToList();
        var first = new DesktopPlan(all.Take(12).ToList(),new List<string>());
        Assert(first.Reservations.Count==12,"first reservations");
        var saved=first.Reservations;
        var justLast=new DesktopPlan(all.Skip(11).Take(1).ToList(),saved);
        Assert(justLast.Waiting==11, "wrong waiting count");
        Assert(DesktopGrid.Distribute(fake, justLast.Windows, CheckWindow)==2,"must create through desktop 3 for just account 12");
        Assert(fake.at[all[11].Info.Hwnd]==Id(3), "last user should remain on third desktop");
        var withNew=new DesktopPlan(new List<WinRow>{all[12],all[11]},saved);
        Assert(withNew.Windows[12]==all[12].Info && withNew.Waiting==11,"new client stole another's slot");
        Assert(DesktopGrid.Distribute(fake,withNew.Windows,CheckWindow)==1,"client 13 requires desktop 4");
        var empty = new DesktopPlan(new List<WinRow>(),saved);
        var blank = new Fake(1);
        Assert(empty.Waiting==12 && DesktopGrid.Distribute(blank,empty.Windows,CheckWindow)==0,"empty desktops created");
        for (int mask=0;mask<4096;mask++)
        {
            var now=all.Take(12).Where((row,i)=>(mask & (1<<i))!=0).Reverse().Select(r=>new WinRow{Info=r.Info}).ToList();
            var plan = new DesktopPlan(now,saved);
            Assert(plan.Reservations.SequenceEqual(saved),"lost reservation");
            Assert(plan.Waiting==12-now.Count,"bad reserved count");
            for(int i=0;i<12;i++)Assert(plan.Windows[i]==(((mask & (1<<i))==0)?null:all[i].Info),"shifted slot after close");
        }
        var fresh=new WinRow {Info = new WinInfo {AccountId="", Hwnd=new IntPtr(7000), HasWindow=true}};
        var paused=new DesktopPlan(new List<WinRow>{fresh},saved);
        Assert(paused.Windows[12]==fresh.Info && paused.Reservations.SequenceEqual(saved),"unknown client took old spot");
        fresh.Info.AccountId="internal-2";
        var returned=new DesktopPlan(new List<WinRow>{fresh},saved);
        Assert(returned.Windows[2]==fresh.Info && returned.Windows.Count==12, "late identity");
        var duplicate=new DesktopPlan(new List<WinRow>{all[2],fresh},saved);
        Assert(duplicate.Reservations.SequenceEqual(saved) && duplicate.Windows.Count==13,"duplicate reservation");
        Console.WriteLine("PASS: 4096 account closure combinations, sparse desktops, new users, late discovery, duplicates.");
    }
    static void PrelaunchAssignments()
    {
        Assert(!new LayoutSettings().UseDesktopGrid, "Virtual desktops must be opt-in");
        var saved = new List<string> { "a", "b", "", "c" };
        var draft = new DesktopAssignments(saved, 4);
        draft.AddDesktop();
        draft.AddDesktop();
        draft.Assign(10, "d");
        draft.Assign(0, "d");
        Assert(draft[10] == "a" && draft[0] == "d", "Cross-desktop swap failed");
        Assert(saved.Count == 4 && saved[0] == "a", "Editing mutated the saved list");
        var slots = draft.Result();
        Assert(slots.Count == 11 && slots[10] == "a", "Lost empty desktop before a reservation");
        var accounts = new[] { "a", "b", "c", "d" }
            .Select(id => new Account { Id = id, Alias = "duplicate" }).ToList();
        var groups = DesktopLaunchGroup.Read(slots, accounts);
        Assert(groups.Count == 2 && groups[1].Number == 3, "Sparse desktops were renumbered");
        Assert(groups[0].Ready(new HashSet<string> { "b" }).Select(a => a.Id)
            .SequenceEqual(new[] { "d", "c" }), "Queue must preserve slot order and skip running clients");
        slots[2] = "d";
        slots[3] = "removed";
        groups = DesktopLaunchGroup.Read(slots, accounts);
        Assert(groups[0].Missing == 1 && groups[0].Members.Count == 2, "Duplicate or missing account queued");
        draft.ClearDesktop(2);
        Assert(draft.Result().Count == 4, "Clearing left trailing empty desktops");
    }

    public static void Main()
    {
        PrelaunchAssignments();
        Grouping();
        InvalidInputs();
        Geometry();
        Reservations();
        Console.WriteLine("PASS: {0} batches, {1} expected failures, {2} assertions, fixed 2x2 geometry.", batches, expectedErrors, checks);
    }
}
