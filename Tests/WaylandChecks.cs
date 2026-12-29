using GlideDesk;
using Barrier = GlideDesk.Barrier;

static class WaylandChecks
{
    public static void Run(Action<bool, string> expect)
    {
        expect(WaylandDevice.Detect("wayland", null) && WaylandDevice.Detect(null, "wayland-1") &&
            !WaylandDevice.Detect("x11", "") && !WaylandDevice.Detect(null, null), "Wayland desktop detection");
        ScreenRect[] screens = [new(-1280, 0, 1280, 800), new(0, 0, 1920, 1080)];
        expect(WaylandDevice.Union(screens) == new ScreenRect(-1280, 0, 3200, 1080), "Wayland desktop union");
        var edges = WaylandDevice.Edges(screens, _ => true, true);
        expect(edges.Length == 5 && edges.Select(e => e.Id).Distinct().Count() == 5 &&
            edges.All(e => e.Id != 0), "one unique Wayland barrier per exposed zone edge");
        expect(edges.Where(e => e.Side == Edge.Top).SequenceEqual(new Barrier[]
        {
            new(2, Edge.Top, -1240, 0, -1, 0),
            new(4, Edge.Top, 0, 0, 1879, 0)
        }), "top barriers protect outer corners and stay within each zone");
        expect(edges.Contains(new(3, Edge.Right, 1920, 40, 1920, 1039)) &&
            edges.Contains(new(5, Edge.Bottom, 0, 1080, 1879, 1080)),
            "right and bottom barriers sit beyond the last pixel");
        var target = new Target();
        var options = new Options { Dwell = 0, Corners = false };
        var router = new Router(new Fake(), options, edge => edge == Edge.Top ? target : null, _ => { });
        expect(WaylandDevice.Edges(screens, router.Armed, router.ProtectCorners)
            .SequenceEqual(new Barrier[] { new(1, Edge.Top, -1280, 0, -1, 0), new(2, Edge.Top, 0, 0, 1919, 0) }),
            "Wayland arms only connected edges");
        router.Tick(new(0, 0), false, 500, Edge.Top);
        expect(router.Active == target, "Wayland uses the triggered edge at a shared corner");
        options.Paused = true;
        router.Tick(default, false, 501);
        expect(router.Active == null && WaylandDevice.Edges(screens, router.Armed, true).Length == 0,
            "pausing drops focus and clears Wayland barriers");
        var dir = Directory.CreateTempSubdirectory("gd-portals-");
        try
        {
            var store = new PairStore(dir.FullName);
            store.SavePortalToken(true, "capture");
            store.SavePortalToken(false, "remote");
            store = new PairStore(dir.FullName);
            expect(store.PortalToken(true) == "capture" && store.PortalToken(false) == "remote",
                "Wayland permissions persist separately for each role");
            store.SavePortalToken(true, "renewed");
            expect(store.PortalToken(true) == "renewed" && store.PortalToken(false) == "remote",
                "Wayland restore token rotates without changing the other role");
            if (!OperatingSystem.IsWindows())
                expect(dir.GetFiles().All(f => f.UnixFileMode == (UnixFileMode.UserRead | UnixFileMode.UserWrite)),
                    "Wayland restore tokens are owner-only");
        }
        finally
        {
            foreach (var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }
    }
}
