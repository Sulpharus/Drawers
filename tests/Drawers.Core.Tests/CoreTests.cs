using Drawers.Core;

namespace Drawers.Core.Tests;

public class LayoutTests
{
    [Fact]
    public void Grid_wraps_into_columns_and_reports_height()
    {
        var m = new LayoutMetrics(80, 90, 4, 4, 10);
        var (slots, height) = LayoutEngine.Arrange(DrawerLayout.Grid, 5, 360, m);
        // inner 340 → 4 columns of 80 (+3 gaps of 4 = 332)
        Assert.Equal(5, slots.Count);
        Assert.Equal(slots[0].Y, slots[3].Y);
        Assert.True(slots[4].Y > slots[0].Y);
        Assert.Equal(10 + 90 + 4 + 90 + 10, height, 3);
    }

    [Theory]
    [InlineData(DrawerLayout.Grid)]
    [InlineData(DrawerLayout.Compact)]
    [InlineData(DrawerLayout.Honeycomb)]
    public void Icon_spacing_does_not_change_with_drawer_width(DrawerLayout layout)
    {
        var m = LayoutMetrics.For(layout, IconSize.Medium, true);
        var (narrow, _) = LayoutEngine.Arrange(layout, 2, 260, m);
        var (wide, _) = LayoutEngine.Arrange(layout, 2, 900, m);
        Assert.Equal(narrow[1].X - narrow[0].X, wide[1].X - wide[0].X, 3);
        Assert.Equal(m.CellWidth + m.GapX, wide[1].X - wide[0].X, 3);
        Assert.Equal(m.Padding, wide[0].X, 3);
    }

    [Fact]
    public void Grid_rows_align_right_or_centre_without_changing_spacing()
    {
        var m = new LayoutMetrics(80, 90, 4, 4, 10);
        // inner 340 → 4 columns; 5 items: a full row and a single item
        var (right, _) = LayoutEngine.Arrange(DrawerLayout.Grid, 5, 360, m, ItemAlignment.Right);
        Assert.Equal(350, right[3].X + right[3].Width, 3);   // full row ends at the right padding
        Assert.Equal(350, right[4].X + right[4].Width, 3);   // so does the short last row
        Assert.Equal(84, right[1].X - right[0].X, 3);
        var (centre, _) = LayoutEngine.Arrange(DrawerLayout.Grid, 1, 360, m, ItemAlignment.Center);
        Assert.Equal(180, centre[0].CenterX, 3);
    }

    [Fact]
    public void New_drawers_center_and_v1_configs_switch_left_to_center()
    {
        Assert.Equal(ItemAlignment.Center, new Drawer().Align);
        var v1 = new DrawersConfig { Version = 1, Drawers = { new Drawer { Align = ItemAlignment.Left }, new Drawer { Align = ItemAlignment.Right } } };
        ConfigStore.Migrate(v1);
        Assert.Equal(ItemAlignment.Center, v1.Drawers[0].Align);
        Assert.Equal(ItemAlignment.Right, v1.Drawers[1].Align);
        Assert.Equal(DrawersConfig.CurrentVersion, v1.Version);
        // Once migrated, a chosen Left stays Left.
        v1.Drawers[0].Align = ItemAlignment.Left;
        ConfigStore.Migrate(v1);
        Assert.Equal(ItemAlignment.Left, v1.Drawers[0].Align);
    }

    [Fact]
    public void Honeycomb_aligns_as_one_block()
    {
        var m = new LayoutMetrics(60, 69.28, 4, 4, 10);
        // inner 400 → 6 columns of step 64 use 380, leaving 20 to shift
        var (left, _) = LayoutEngine.Arrange(DrawerLayout.Honeycomb, 7, 420, m);
        var (right, _) = LayoutEngine.Arrange(DrawerLayout.Honeycomb, 7, 420, m, ItemAlignment.Right);
        double shift = right[0].X - left[0].X;
        Assert.Equal(20, shift, 3);
        Assert.All(Enumerable.Range(0, 7), i => Assert.Equal(left[i].X + shift, right[i].X, 3));
    }

    [Fact]
    public void Tuning_overrides_only_the_values_it_sets()
    {
        var d = LayoutMetrics.For(DrawerLayout.Grid, IconSize.Medium, true);
        var t = LayoutMetrics.For(DrawerLayout.Grid, IconSize.Medium, true, new LayoutTuning { GapX = 20, Icon = 50 });
        Assert.Equal(20, t.GapX);
        Assert.Equal(d.GapY, t.GapY);
        Assert.Equal(50, t.Icon);
        Assert.Equal(50 + 36, t.CellWidth); // cell default follows the icon
        Assert.True(new LayoutTuning().IsEmpty);
        Assert.False(new LayoutTuning { Padding = 3 }.IsEmpty);
    }

    [Fact]
    public void Honeycomb_offsets_odd_rows_by_half_a_cell()
    {
        var m = new LayoutMetrics(60, 69.28, 4, 4, 10);
        var (slots, _) = LayoutEngine.Arrange(DrawerLayout.Honeycomb, 7, 300, m);
        // inner 280, step 64 → 4 cols; row0: 4, row1: 3
        Assert.Equal(slots[0].Y, slots[3].Y);
        Assert.NotEqual(slots[0].Y, slots[4].Y);
        Assert.Equal(slots[0].X + 32, slots[4].X, 3);
    }

    [Fact]
    public void List_rows_span_full_width()
    {
        var m = LayoutMetrics.For(DrawerLayout.List, IconSize.Medium, true);
        var (slots, _) = LayoutEngine.Arrange(DrawerLayout.List, 3, 300, m);
        Assert.All(slots, s => Assert.Equal(300 - 2 * m.Padding, s.Width, 3));
    }

    [Fact]
    public void Insert_index_uses_nearest_slot_side()
    {
        var m = new LayoutMetrics(80, 90, 4, 4, 10);
        var (slots, _) = LayoutEngine.Arrange(DrawerLayout.Grid, 4, 360, m);
        Assert.Equal(0, LayoutEngine.InsertIndexAt(slots, slots[0].X + 5, slots[0].CenterY, DrawerLayout.Grid));
        Assert.Equal(2, LayoutEngine.InsertIndexAt(slots, slots[1].X + 75, slots[1].CenterY, DrawerLayout.Grid));
        Assert.Equal(0, LayoutEngine.InsertIndexAt(Array.Empty<Slot>(), 0, 0, DrawerLayout.Grid));
    }
}

public class LogicTests
{
    [Theory]
    [InlineData(11, 24, 0, 0)]
    [InlineData(13, 24, 0, 24)]
    [InlineData(50, 24, 2, 50)]
    [InlineData(-13, 24, 0, -24)]
    public void Snap_rounds_to_nearest_grid_line(int v, int grid, int origin, int expected)
        => Assert.Equal(expected, Snapping.Snap(v, grid, origin));

    [Fact]
    public void SnapSize_respects_minimum()
    {
        Assert.Equal(96, Snapping.SnapSize(0, 100, 24, 0, 48));
        Assert.Equal(48, Snapping.SnapSize(0, 10, 24, 0, 48));
    }

    [Theory]
    [InlineData("Report.PDF", "*.pdf; *.docx", true)]
    [InlineData("a.docx", "*.pdf,*.docx", true)]
    [InlineData("a.doc", "*.docx", false)]
    [InlineData("IMG_001.jpg", "IMG_???.jpg", true)]
    [InlineData("anything", "*", true)]
    public void Glob_matches_case_insensitively(string name, string patterns, bool expected)
        => Assert.Equal(expected, Glob.IsMatch(name, patterns));

    [Fact]
    public void UniquePath_appends_counter()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\d\a.txt", @"C:\d\a (2).txt" };
        Assert.Equal(@"C:\d\a (3).txt", FileNaming.UniquePath(@"C:\d", "a.txt", taken.Contains));
        Assert.Equal(@"C:\d\b.txt", FileNaming.UniquePath(@"C:\d", "b.txt", taken.Contains));
    }

    [Theory]
    [InlineData("Dev/Tools", "Dev_Tools")]
    [InlineData("  ", "Drawer")]
    [InlineData("Games.", "Games")]
    public void SanitizeFolderName(string input, string expected) => Assert.Equal(expected, FileNaming.SanitizeFolderName(input));

    [Theory]
    [InlineData("setup.exe.crdownload", true)]
    [InlineData("~$report.docx", true)]
    [InlineData("desktop.ini", true)]
    [InlineData("report.docx", false)]
    public void Temp_files_are_ignored(string name, bool expected) => Assert.Equal(expected, FileNaming.IsTempOrSystem(name));

    [Fact]
    public void Sort_most_used_then_name()
    {
        var items = new[]
        {
            new DrawerItem { Name = "b", LaunchCount = 1 },
            new DrawerItem { Name = "a", LaunchCount = 1 },
            new DrawerItem { Name = "c", LaunchCount = 5 },
        };
        Assert.Equal(new[] { "c", "a", "b" }, ItemSorter.Sort(items, SortMode.MostUsed).Select(i => i.Name));
        Assert.Equal(new[] { "b", "a", "c" }, ItemSorter.Sort(items, SortMode.Manual).Select(i => i.Name));
    }
}

public class UrlTests
{
    [Theory]
    [InlineData("github.com", "https://github.com/")]
    [InlineData("http://example.org/x", "http://example.org/x")]
    public void Normalize_adds_scheme(string input, string expected)
    {
        Assert.True(UrlHelper.TryNormalize(input, out var uri));
        Assert.Equal(expected, uri.ToString());
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://x.com")]
    [InlineData("localhost")]
    public void Normalize_rejects_garbage(string input) => Assert.False(UrlHelper.TryNormalize(input, out _));

    [Fact]
    public void Icon_candidates_prefer_large_and_skip_svg()
    {
        const string html = """
            <html><head><title> My  Site &amp; Co </title>
            <link rel="icon" href="/fav-16.png" sizes="16x16">
            <link rel="apple-touch-icon" href="/touch.png">
            <link rel='icon' type='image/svg+xml' href='/logo.svg'>
            <link rel="icon" href="https://cdn.x.com/i-64.png" sizes="64x64">
            </head></html>
            """;
        var page = new Uri("https://site.com/page");
        var c = UrlHelper.IconCandidates(html, page);
        Assert.Equal("https://site.com/touch.png", c[0].ToString());
        Assert.Equal("https://cdn.x.com/i-64.png", c[1].ToString());
        Assert.DoesNotContain(c, u => u.AbsolutePath.EndsWith(".svg"));
        Assert.Equal("https://site.com/favicon.ico", c[^1].ToString());
        Assert.Equal("My Site & Co", UrlHelper.Title(html));
    }

    [Fact]
    public void Name_from_host() => Assert.Equal("Github", UrlHelper.NameFromHost(new Uri("https://www.github.com")));
}

public class DuplicateTests
{
    [Fact]
    public void Canonical_ignores_case_quotes_and_trailing_slashes()
    {
        Assert.Equal(Duplicates.Canonical(@"""C:\Games\Steam.exe"""), Duplicates.Canonical(@"c:\games\steam.exe"));
        Assert.Equal(Duplicates.Canonical("https://github.com/"), Duplicates.Canonical("HTTPS://GitHub.com"));
        Assert.Equal(Duplicates.Canonical("steam://rungameid/410110"), Duplicates.Canonical(" steam://rungameid/410110 "));
        Assert.NotEqual(Duplicates.Canonical("steam://rungameid/410110"), Duplicates.Canonical("steam://rungameid/410111"));
    }

    [Fact]
    public void Later_duplicates_keep_the_first_occurrence()
    {
        var keys = new[] { "a", "B", "A", "c", "b", "a/" };
        Assert.Equal(new[] { 2, 4, 5 }, Duplicates.LaterDuplicates(keys));
    }

    [Fact]
    public void Names_match_case_insensitively()
    {
        Assert.True(Duplicates.SameName("Steam ", "steam"));
        Assert.False(Duplicates.SameName("Steam", "Steam (2)"));
    }
}

public class ConfigStoreTests
{
    [Fact]
    public void Saving_over_a_file_changed_by_someone_else_keeps_their_copy()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "config.json");
            var store = new ConfigStore(path);
            var cfg = store.Load();
            cfg.Drawers.Add(new Drawer { Title = "Mine" });
            store.Save(cfg);
            Assert.False(Directory.Exists(store.BackupDir)); // our own previous save: nothing to keep

            // Another writer (a restore, another Drawers) replaces the file while we run…
            var theirs = new DrawersConfig { Drawers = { new Drawer { Title = "Theirs" } } };
            new ConfigStore(path).Save(theirs);
            // …and our next save must not lose it.
            store.Save(cfg);
            var kept = Directory.GetFiles(store.BackupDir, "config-*-replaced.json").Single();
            Assert.Equal("Theirs", new ConfigStore(kept).Load().Drawers[0].Title);
            Assert.Equal("Mine", new ConfigStore(path).Load().Drawers[0].Title);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Snapshots_keep_only_the_newest()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ConfigStore(Path.Combine(dir.FullName, "config.json"));
            Assert.Null(store.Snapshot());
            store.Save(new DrawersConfig());
            Directory.CreateDirectory(store.BackupDir);
            for (int i = 0; i < ConfigStore.SnapshotsKept + 5; i++)
                File.WriteAllText(Path.Combine(store.BackupDir, $"config-20200101-0000{i:D2}.json"), "{}");
            Assert.NotNull(store.Snapshot("startup"));
            var left = Directory.GetFiles(store.BackupDir, "config-*.json");
            Assert.Equal(ConfigStore.SnapshotsKept, left.Length);
            Assert.Contains(left, f => f.EndsWith("-startup.json"));
            Assert.NotNull(store.LastSnapshot());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Round_trips_and_falls_back_to_backup()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ConfigStore(Path.Combine(dir.FullName, "config.json"));
            Assert.Empty(store.Load().Drawers);

            var cfg = new DrawersConfig();
            cfg.Drawers.Add(new Drawer { Title = "Dev", Layout = DrawerLayout.Honeycomb, Bounds = new(1, 2, 3, 4) });
            store.Save(cfg);
            cfg.Drawers[0].Title = "Dev 2";
            store.Save(cfg); // creates .bak with "Dev"

            var loaded = store.Load();
            Assert.Equal("Dev 2", loaded.Drawers[0].Title);
            Assert.Equal(DrawerLayout.Honeycomb, loaded.Drawers[0].Layout);
            Assert.Equal(new PixelRect(1, 2, 3, 4), loaded.Drawers[0].Bounds);

            File.WriteAllText(store.Path, "{ corrupt");
            Assert.Equal("Dev", store.Load().Drawers[0].Title);
        }
        finally { dir.Delete(true); }
    }
}

public class DesktopCategoryTests
{
    [Theory]
    [InlineData("Steam.lnk", false, "Apps")]
    [InlineData("Report.PDF", false, "Documents")]
    [InlineData("photo.jpeg", false, "Pictures")]
    [InlineData("clip.mp4", false, "Media")]
    [InlineData("backup.7z", false, "Archives")]
    [InlineData("notes", false, "Other")]
    [InlineData("Projects", true, "Folders")]
    public void Classifies_by_extension(string name, bool dir, string expected)
        => Assert.Equal(expected, DesktopCategories.Classify(name, dir));

    [Fact]
    public void Only_extension_categories_get_rules()
    {
        Assert.Contains("*.lnk", DesktopCategories.RulePatterns(DesktopCategories.Apps));
        Assert.Null(DesktopCategories.RulePatterns(DesktopCategories.Folders));
        Assert.Null(DesktopCategories.RulePatterns(DesktopCategories.Other));
    }
}

public class ArrangementTests
{
    static readonly PixelRect Work = new(0, 0, 1000, 800);

    [Fact]
    public void Keeps_units_fully_on_screen()
    {
        Assert.Equal(new PixelRect(0, 0, 200, 100), Arrangement.KeepInside(new PixelRect(-50, -20, 200, 100), Work));
        Assert.Equal(new PixelRect(800, 700, 200, 100), Arrangement.KeepInside(new PixelRect(950, 790, 200, 100), Work));
    }

    [Fact]
    public void Free_move_is_taken_as_is()
    {
        var cur = new PixelRect(0, 0, 100, 100);
        var to = new PixelRect(400, 400, 100, 100);
        Assert.Equal(to, Arrangement.ResolveMove(cur, to, new[] { new PixelRect(200, 0, 100, 100) }, 8, 24));
    }

    [Fact]
    public void Blocked_move_slides_along_the_free_axis()
    {
        var cur = new PixelRect(0, 0, 100, 100);
        var wall = new PixelRect(150, 0, 100, 300);
        // dragging right and down into the wall: only the downward part is free
        var r = Arrangement.ResolveMove(cur, new PixelRect(120, 200, 100, 100), new[] { wall }, 8, 24);
        Assert.Equal(new PixelRect(0, 200, 100, 100), r);
    }

    [Fact]
    public void Blocked_move_stops_short_of_the_neighbour()
    {
        var cur = new PixelRect(0, 0, 100, 100);
        var wall = new PixelRect(300, 0, 100, 100);
        var r = Arrangement.ResolveMove(cur, new PixelRect(260, 0, 100, 100), new[] { wall }, 8, 10);
        Assert.NotNull(r);
        Assert.False(Arrangement.Overlaps(r!.Value, wall, 8));
        Assert.True(r.Value.X > 150);
    }

    [Fact]
    public void Already_overlapping_neighbours_do_not_trap()
    {
        var cur = new PixelRect(0, 0, 100, 100);
        var overlapping = new PixelRect(50, 50, 100, 100);
        Assert.Equal(new PixelRect(0, 300, 100, 100),
            Arrangement.ResolveMove(cur, new PixelRect(0, 300, 100, 100), new[] { overlapping }, 8, 24));
    }

    [Fact]
    public void Free_space_stops_at_neighbours_and_screen()
    {
        var unit = new PixelRect(100, 100, 200, 100);
        var below = new PixelRect(150, 400, 100, 100);
        var right = new PixelRect(500, 120, 100, 50);
        var far = new PixelRect(700, 600, 50, 50); // neither same rows nor same columns
        var l = Arrangement.FreeSpace(unit, Work, new[] { below, right, far }, 8);
        Assert.Equal(new Limits(0, 0, 492, 392), l);
    }

    [Fact]
    public void Stack_gives_the_open_drawer_only_what_fits()
    {
        // 3 drawers, titles 30, gap 4, top 100: rolled-up stack ends at 100 + 90 + 8 = 198
        var h = Arrangement.StackHeights(new[] { 300, 500, 200 }, 1, 30, 100, 400, 4);
        Assert.Equal(new[] { 30, 232, 30 }, h); // 30 + (400 - 198)
        Assert.Equal(new[] { 30, 30, 30 }, Arrangement.StackHeights(new[] { 300, 500, 200 }, -1, 30, 100, 400, 4));
        Assert.Equal(new[] { 200, 30 }, Arrangement.StackHeights(new[] { 200, 300 }, 0, 30, 0, 800, 4));
    }
}
