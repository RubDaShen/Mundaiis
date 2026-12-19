// Turns part of a world built in Minecraft (Java Edition) into a land the living wallpaper can show. It reads
// the world's own files (and changes nothing in them), cuts out the box of blocks that Mundaiis looks into,
// from where the player stands and facing the way the player faces, and writes it as a layout file: which
// kind of block is where, in Mundaiis' own kinds, and where the eye is. Stairs, slabs, walls, fences, panes,
// doors, trapdoors, torches, lanterns and the like keep their shapes: each is written as a few boxes within
// its block. Mundaiis draws all of it with its own pictures: nothing of the game's is copied. Run it with
// tools\import-world.cmd. A land it writes into assets\lands (where it puts them unless told otherwise) can
// then be picked in Mundaiis' menu as the scene that the living wallpaper shows, and build.cmd packs those
// lands into Mundaiis.exe.
//   usage: ImportWorld [world's name] [list] [saves=<folder>] [out=<file.land>] [x=<n> y=<n> z=<n>]
//                      [facing=north|east|south|west] [tilt=<degrees>] [show=no]
//   With no name: the world played last. With no x and z: from where the player stands, looking the way the
//   player looks. x, y, z: where the feet are to be instead (a whole number for x or z means the middle of
//   that block; with no y: on the ground there); the picture then faces south and looks 4 degrees up, unless
//   facing and tilt say otherwise. tilt: degrees up from level.
//   show=no: does not open the land in Mundaiis' preview afterwards.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using Mundaiis;

/// Reads Minecraft's own way of writing data down (NBT): named values, lists of them, tables of numbers.
/// What comes out: a Dictionary for a group of named values, a List for a list, a string, an int, a long, a
/// double, or an array of bytes, ints or longs.
sealed class Nbt
{
    readonly byte[] d;
    int at;

    Nbt(byte[] data) { d = data; }

    public static Dictionary<string, object> Read(byte[] data)
    {
        var n = new Nbt(data);
        if (data.Length < 3 || n.Byte() != 10) throw new InvalidDataException("This is not Minecraft data.");
        n.Text();                                       // (the whole thing's own name: empty)
        return n.Group();
    }

    int Byte() { return d[at++]; }
    int Short() { int v = (short)((d[at] << 8) | d[at + 1]); at += 2; return v; }
    int Int() { int v = (d[at] << 24) | (d[at + 1] << 16) | (d[at + 2] << 8) | d[at + 3]; at += 4; return v; }
    long Long() { long v = 0; for (int i = 0; i < 8; i++) v = (v << 8) | d[at++]; return v; }
    string Text() { int n = (d[at] << 8) | d[at + 1]; at += 2; string s = Encoding.UTF8.GetString(d, at, n); at += n; return s; }

    Dictionary<string, object> Group()
    {
        var group = new Dictionary<string, object>();
        for (;;)
        {
            int kind = Byte();
            if (kind == 0) return group;
            string name = Text();
            group[name] = Value(kind);
        }
    }

    object Value(int kind)
    {
        switch (kind)
        {
            case 1: return (int)(sbyte)d[at++];
            case 2: return Short();
            case 3: return Int();
            case 4: return Long();
            case 5: { int bits = Int(); return (double)BitConverter.ToSingle(BitConverter.GetBytes(bits), 0); }
            case 6: return BitConverter.Int64BitsToDouble(Long());
            case 7: { int n = Int(); var a = new byte[n]; Buffer.BlockCopy(d, at, a, 0, n); at += n; return a; }
            case 8: return Text();
            case 9:
            {
                int of = Byte(), n = Int();
                var list = new List<object>(n > 0 ? n : 0);
                for (int i = 0; i < n; i++) list.Add(Value(of));
                return list;
            }
            case 10: return Group();
            case 11: { int n = Int(); var a = new int[n]; for (int i = 0; i < n; i++) a[i] = Int(); return a; }
            case 12: { int n = Int(); var a = new long[n]; for (int i = 0; i < n; i++) a[i] = Long(); return a; }
            default: throw new InvalidDataException("Minecraft data of a kind this tool does not know (" + kind + ").");
        }
    }

    // ------------------------------------------------------------------ getting at what was read

    public static object At(object group, string name)
    {
        var g = group as Dictionary<string, object>;
        object v;
        return g != null && g.TryGetValue(name, out v) ? v : null;
    }

    public static string TextAt(object group, string name) { return At(group, name) as string; }

    public static double Number(object v)
    {
        if (v is int) return (int)v;
        if (v is long) return (long)v;
        if (v is double) return (double)v;
        return double.NaN;
    }

    /// A list's numbers (a position, a direction), or null.
    public static double[] Numbers(object list)
    {
        var l = list as List<object>;
        if (l == null) return null;
        var a = new double[l.Count];
        for (int i = 0; i < a.Length; i++) a[i] = Number(l[i]);
        return a;
    }

    // ------------------------------------------------------------------ unpacking

    static byte[] All(Stream from)
    {
        using (var to = new MemoryStream()) { from.CopyTo(to); return to.ToArray(); }
    }

    public static byte[] Gunzip(byte[] data, int at, int n)
    {
        using (var packed = new GZipStream(new MemoryStream(data, at, n), CompressionMode.Decompress)) return All(packed);
    }

    /// (The two bytes that say "zlib" come first and are stepped over.)
    public static byte[] Inflate(byte[] data, int at, int n)
    {
        using (var packed = new DeflateStream(new MemoryStream(data, at + 2, n - 2), CompressionMode.Decompress)) return All(packed);
    }

    /// A file's bytes, read even while the game has the file open.
    public static byte[] File(string path)
    {
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) return All(f);
    }
}

/// From a Minecraft block (its name, and what else the world says about it) to what Mundaiis has for it.
static class Kinds
{
    // what a rule can make of a block, besides one of Mundaiis' own kinds
    public const int Empty = 255;                           // nothing to show
    public const int SnowLayer = 250;                       // a layer of snow: the block it lies on turns to snow
    public const int Tuft = 240, Door = 241, Wild = 242;    // (which tuft, which half of the door, which colour: settled later)

    // ...and how well that shows the block, for the report at the end
    public const int Shown = 0, Nothing = 1, LeftOut = 2, Whole = 3, Rock = 4;

    /// The rules. Each: what the blocks become, then the blocks' names (a * at an end of a name stands for
    /// anything there). They are tried in order, and the first that fits wins. After what the blocks become,
    /// a ~ says that a whole block stands in for a slighter shape (a cactus), and a ? that
    /// Mundaiis has no picture of its own for them yet: the report tells of both. "out" is for things too
    /// slight to show at all. A block that no rule fits is shown as rock, and told of too.
    ///
    /// Stairs, slabs, walls, fences, panes, doors, torches and the like are given their own shapes first
    /// (see Shapes). The rules still matter for them: they say what such a block is made of (stairs of
    /// spruce: what "spruce_planks" becomes), and what becomes of it should its shape not be made out.
    static readonly string[] Rules =
    {
        "air: air cave_air void_air light barrier structure_void",
        "snowlayer: snow",
        "water: water bubble_column seagrass tall_seagrass kelp kelp_plant",
        // too slight to show
        "out: *_carpet pink_petals vine glow_lichen sculk_vein lily_pad *_button lever tripwire*",
        "out: redstone_wire *rail ladder *_sign *_banner *_pressure_plate cobweb fire soul_fire *torch end_rod",
        "out: *chain iron_bars *_bars flower_pot potted_* *_head *_skull *candle *_cake cake *_bud amethyst_cluster",
        "out: pointed_dripstone hanging_roots spore_blossom cave_vines* weeping_vines* twisting_vines*",
        "out: bamboo_sapling *_fence *_fence_gate *_trapdoor scaffolding",
        "out: *_fungus crimson_roots warped_roots nether_sprouts *_coral_fan *_wall_fan *_coral",
        "out: sea_pickle turtle_egg *_egg big_dripleaf* small_dripleaf *_sapling mangrove_propagule cocoa",
        "out: nether_portal end_portal* moving_piston repeater comparator *_hanging_sign bell lightning_rod",
        "out: conduit resin_clump pale_hanging_moss *eyeblossom frogspawn dried_ghast",
        // what grows on the ground
        "tuft: short_grass grass tall_grass fern large_fern bush firefly_bush sweet_berry_bush dead_bush",
        "tuft: short_dry_grass tall_dry_grass wheat carrots potatoes beetroots melon_stem pumpkin_stem",
        "tuft: attached_* nether_wart torchflower_crop pitcher_crop",
        "mushroom_brown: brown_mushroom",
        "mushroom_red: red_mushroom",
        "cane: sugar_cane bamboo",
        "litter: leaf_litter",
        "flower_red: cactus_flower poppy red_tulip rose_bush pink_tulip peony wither_rose",
        "flower_yellow: dandelion sunflower torchflower orange_tulip",
        "wild: wildflowers",
        "flower_blue: cornflower blue_orchid allium lilac pitcher_plant",
        "flower_white: oxeye_daisy azure_bluet white_tulip lily_of_the_valley",
        // lights
        "lamp: *lantern glowstone shroomlight *_froglight redstone_lamp",
        "lava: lava",
        "magma: magma_block",
        // the ground
        "grass: grass_block",
        "turf: moss_block pale_moss_block",
        "turf~: cactus",
        "path: dirt_path",
        "dirt: dirt coarse_dirt rooted_dirt farmland mud podzol mycelium muddy_mangrove_roots soul_sand",
        "dirt: soul_soil *terracotta brown_mushroom_block packed_mud",
        "sand: *sandstone* sand red_sand suspicious_sand end_stone hay_block mushroom_stem bone_block",
        "snow: snow_block powder_snow ice packed_ice blue_ice frosted_ice white_wool white_concrete*",
        "stone: nether_quartz_ore",
        "snow: quartz* *_quartz* calcite",
        "roof: red_mushroom_block red_wool red_concrete* nether_wart_block *_shingles",
        "roof~: *_bed",
        // wood and leaves
        "pineleaves: spruce_leaves",
        "leaves: *_leaves *wart_block azalea flowering_azalea",
        "pinelog: *spruce_log *spruce_wood *dark_oak_log *dark_oak_wood",
        "log: *_log *_wood *_hyphae mangrove_roots *campfire",
        "door: *_door",
        "window: *glass",
        "window~: *glass_pane",
        "planks: *_planks crafting_table bookshelf chiseled_bookshelf barrel *chest composter loom lectern",
        "planks: fletching_table cartography_table smithing_table note_block jukebox beehive bee_nest *_shelf",
        "planks~: oak_* spruce_* birch_* jungle_* acacia_* dark_oak_* mangrove_* cherry_* pale_oak_* bamboo_*",
        "planks~: crimson_* warped_*",
        // stone, laid and rough
        "dark: coal_block black_concrete* black_wool *obsidian *blackstone netherite_block",
        "cobble: *cobble* *brick* *_tiles *_tile_* furnace blast_furnace smoker stonecutter grindstone",
        "cobble: dispenser dropper observer *piston* anvil *_anvil cauldron *_cauldron hopper",
        "cobble~: *_slab *_stairs *_wall",
        "stone: stone smooth_stone *_ore andesite diorite granite polished_* *deepslate tuff dripstone_block",
        "stone: *basalt bedrock netherrack *gravel clay *amethyst* sculk* *_stone",
        "stone?: *concrete *concrete_powder *_block *_wool",
    };

    static readonly List<string> names = new List<string>();        // each rule's name, what it makes of the block, how well that shows it
    static readonly List<int> makes = new List<int>(), shows = new List<int>();

    static Kinds()
    {
        foreach (string rule in Rules)
        {
            int colon = rule.IndexOf(':');
            string what = rule.Substring(0, colon);
            int show = what == "air" ? Nothing : (what == "out" ? LeftOut : Shown);
            if (what.EndsWith("~")) { show = Whole; what = what.Substring(0, what.Length - 1); }
            else if (what.EndsWith("?")) { show = Rock; what = what.Substring(0, what.Length - 1); }
            foreach (string name in rule.Substring(colon + 1).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                names.Add(name); makes.Add(Word(what)); shows.Add(show);
            }
        }
    }

    static int Word(string what)
    {
        switch (what)
        {
            case "air": case "out": return Empty;
            case "snowlayer": return SnowLayer;
            case "tuft": return Tuft;
            case "wild": return Wild;
            case "door": return Door;
            case "stone": return Blockland.Stone;
            case "dirt": return Blockland.Dirt;
            case "grass": return Blockland.Grass;
            case "sand": return Blockland.Sand;
            case "snow": return Blockland.Snow;
            case "water": return Blockland.Water;
            case "log": return Blockland.Log;
            case "leaves": return Blockland.Leaves;
            case "pinelog": return Blockland.PineLog;
            case "pineleaves": return Blockland.PineLeaves;
            case "planks": return Blockland.Planks;
            case "roof": return Blockland.Roof;
            case "cobble": return Blockland.Cobble;
            case "window": return Blockland.Window;
            case "path": return Blockland.Path;
            case "lamp": return Blockland.Lamp;
            case "turf": return Blockland.Turf;
            case "flower_red": return Blockland.FlowerRed;
            case "flower_yellow": return Blockland.FlowerYellow;
            case "flower_white": return Blockland.FlowerWhite;
            case "flower_blue": return Blockland.FlowerBlue;
            case "mushroom_brown": return Blockland.MushroomBrown;
            case "mushroom_red": return Blockland.MushroomRed;
            case "cane": return Blockland.Cane;
            case "litter": return Blockland.Litter;
            case "lava": return Blockland.Lava;
            case "magma": return Blockland.Magma;
            case "dark": return Blockland.Iron;
        }
        throw new InvalidOperationException("A rule makes blocks into \"" + what + "\", which Mundaiis does not have.");
    }

    static bool Fits(string pattern, string name)
    {
        int n = pattern.Length;
        bool head = pattern[0] == '*', tail = pattern[n - 1] == '*';
        if (head && tail && n > 1) return name.Contains(pattern.Substring(1, n - 2));
        if (head) return name.EndsWith(pattern.Substring(1), StringComparison.Ordinal);
        if (tail) return name.StartsWith(pattern.Substring(0, n - 1), StringComparison.Ordinal);
        return name == pattern;
    }

    public static bool Small(int made) { return made >= Blockland.FirstSmall && made < Blockland.Slight; }

    /// What the rules make of a name, and how well that shows it. (The name without "minecraft:".)
    public static int Plain(string name, out int show)
    {
        for (int i = 0; i < names.Count; i++)
            if (Fits(names[i], name)) { show = shows[i]; return makes[i]; }
        show = Rock;                                    // (no rule for it: taken for some kind of rock)
        return Blockland.Stone;
    }

    /// What a block becomes: one of Mundaiis' kinds, or Empty, or SnowLayer, Tuft or Wild (which the land
    /// as a whole settles); and, in `show`, how well that shows it. `layers`, `half` and `waterlogged` are
    /// what the world says of the block under those names, or null.
    public static int Of(string name, string layers, string half, string waterlogged, out int show)
    {
        int colon = name.IndexOf(':');
        if (colon >= 0) name = name.Substring(colon + 1);
        int made = Plain(name, out show);
        int deep;
        if (made == SnowLayer && layers != null && int.TryParse(layers, out deep) && deep >= 5) made = Blockland.Snow;
        bool slight = made == Tuft || made == Wild || Small(made);
        if (half == "upper" && slight) { made = Empty; slight = false; }       // (the top half of a tall plant)
        if (made == Door) made = half == "upper" ? Blockland.DoorHigh : Blockland.DoorLow;
        if (waterlogged == "true" && (made == Empty || slight)) made = Blockland.Water;
        return made;
    }
}

//// The blocks that Mundaiis shows in a shape of their own, as the game does: stairs, slabs, walls, fences
/// and their gates, panes and bars, doors and trapdoors, torches, lanterns, and a few more. A shape is a
/// few boxes within the block's cell (see Blockland.Boxes), each made of one of Mundaiis' kinds. They are
/// worked out here in the game's own directions (x east, y up, z south, sixteen steps to a cell), from
/// what the world says of the block (which way it faces, what it joins on to), and then turned the way
/// the land is turned.
static class Shapes
{
    public const int None = 0, Stairs = 1, Slab = 2, Wall = 3, Fence = 4, Gate = 5, Pane = 6, Bars = 7, Trapdoor = 8, Door = 9,
        Torch = 10, WallTorch = 11, Lantern = 12, Chain = 13, Plate = 14, Carpet = 15, Pad = 16, Ladder = 17, Pot = 18,
        Campfire = 19, Fire = 20, Lichen = 21, Vine = 22, Cake = 23, Bell = 24, Pickle = 25, Egg = 26, Bed = 27;

    /// Every shape made so far: seven bytes a box (where it begins along x, y and z, where it ends, and
    /// what it is made of), in the land's own directions.
    public static readonly List<byte[]> All = new List<byte[]>();
    static readonly Dictionary<string, int> numberOf = new Dictionary<string, int>();
    static readonly Dictionary<string, int> sortOf = new Dictionary<string, int>();
    static readonly List<int> now = new List<int>();            // the boxes of the shape being made, seven numbers each
    static int rightX, rightZ, forwardX, forwardZ;              // the land's two ways across, in the game's x and z

    static readonly string[] Woods = { "oak", "spruce", "birch", "jungle", "acacia", "dark_oak", "mangrove", "cherry", "pale_oak",
        "bamboo", "crimson", "warped" };
    static readonly string[] Sides = { "down", "up", "north", "south", "west", "east" };
    // where on a face lichen grows, and vines hang: patches, each from (a, b) to (a, b) across the face
    static readonly int[] LichenPatches = { 1, 2, 7, 8, 8, 0, 14, 5, 6, 9, 12, 15, 0, 10, 5, 15, 12, 6, 16, 11 };
    static readonly int[] VinePatches = { 1, 0, 4, 16, 6, 4, 9, 16, 11, 0, 14, 11 };
    // where sea pickles stand in their cell, and where turtle eggs lie: for one of them to four, six numbers a box
    static readonly int[][] Pickles =
    {
        new[] { 6, 0, 6, 10, 6, 10 },
        new[] { 3, 0, 3, 7, 6, 7, 8, 0, 8, 12, 4, 12 },
        new[] { 6, 0, 9, 10, 6, 13, 2, 0, 2, 6, 4, 6, 8, 0, 4, 12, 6, 8 },
        new[] { 2, 0, 2, 6, 6, 6, 9, 0, 10, 13, 4, 14, 9, 0, 2, 13, 6, 6, 2, 0, 8, 6, 7, 12 },
    };
    static readonly int[][] Eggs =
    {
        new[] { 5, 0, 4, 9, 7, 8 },
        new[] { 5, 0, 4, 9, 7, 8, 1, 0, 7, 5, 5, 11 },
        new[] { 5, 0, 4, 9, 7, 8, 1, 0, 7, 5, 5, 11, 11, 0, 7, 14, 4, 10 },
        new[] { 5, 0, 4, 9, 7, 8, 1, 0, 7, 5, 5, 11, 11, 0, 7, 14, 4, 10, 6, 0, 9, 10, 4, 13 },
    };

    /// Says how the land is turned: which way in the game is to its right, and which way forward.
    public static void Turned(int rx, int rz, int fx, int fz) { rightX = rx; rightZ = rz; forwardX = fx; forwardZ = fz; }

    /// Which sort of shaped block a name is (the name without "minecraft:"), or None.
    public static int Sort(string name)
    {
        int sort;
        if (sortOf.TryGetValue(name, out sort)) return sort;
        sort = None;
        if (Ends(name, "_stairs")) sort = Stairs;
        else if (Ends(name, "_slab")) sort = Slab;
        else if (Ends(name, "_wall")) sort = Wall;
        else if (Ends(name, "_fence_gate")) sort = Gate;
        else if (Ends(name, "_fence")) sort = Fence;
        else if (Ends(name, "glass_pane")) sort = Pane;
        else if (Ends(name, "_bars")) sort = Bars;
        else if (Ends(name, "_trapdoor")) sort = Trapdoor;
        else if (Ends(name, "_door")) sort = Door;
        else if (Ends(name, "wall_torch")) sort = WallTorch;
        else if (Ends(name, "torch")) sort = Torch;
        else if (Ends(name, "lantern") && name != "sea_lantern" && name != "jack_o_lantern") sort = Lantern;
        else if (name == "chain" || Ends(name, "_chain")) sort = Chain;
        else if (Ends(name, "_pressure_plate")) sort = Plate;
        else if (Ends(name, "_carpet")) sort = Carpet;
        else if (name == "lily_pad") sort = Pad;
        else if (name == "ladder") sort = Ladder;
        else if (name == "flower_pot" || name.StartsWith("potted_", StringComparison.Ordinal)) sort = Pot;
        else if (Ends(name, "campfire")) sort = Campfire;
        else if (name == "fire" || name == "soul_fire") sort = Fire;
        else if (name == "glow_lichen") sort = Lichen;
        else if (name == "vine") sort = Vine;
        else if (Ends(name, "cake")) sort = Cake;
        else if (name == "bell") sort = Bell;
        else if (name == "sea_pickle") sort = Pickle;
        else if (name == "turtle_egg") sort = Egg;
        else if (Ends(name, "_bed")) sort = Bed;
        sortOf[name] = sort;
        return sort;
    }

    static bool Ends(string name, string with) { return name.EndsWith(with, StringComparison.Ordinal); }

    /// What the world says of a block under a name, or `otherwise` if it says nothing.
    static string Said(object said, string name, string otherwise) { return Nbt.TextAt(said, name) ?? otherwise; }

    static bool On(object said, string name) { return Nbt.TextAt(said, name) == "true"; }

    /// The number the world gives a block under a name, kept between `least` and `most`.
    static int Count(object said, string name, int least, int most)
    {
        int count;
        if (!int.TryParse(Said(said, name, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out count)) count = least;
        return Math.Max(least, Math.Min(most, count));
    }

    /// The kind of Mundaiis' that comes nearest the colour of a dyed thing (a carpet, a bed), or -1 if none does.
    static int Dyed(string colour)
    {
        switch (colour)
        {
            case "white": return Blockland.Snow;
            case "light_gray": return Blockland.Stone;
            case "gray": case "black": return Blockland.Iron;
            case "red": return Blockland.Roof;
            case "brown": return Blockland.Dirt;
            case "yellow": return Blockland.Sand;
            case "green": case "lime": case "moss": case "pale_moss": return Blockland.Turf;
        }
        return -1;
    }

    /// How high a wall's arm to one side stands, in sixteenths (0: it has none there).
    static int Arm(object said, string side)
    {
        string v = Nbt.TextAt(said, side);
        return v == "tall" ? 16 : (v == "low" || v == "true" ? 14 : 0);
    }

    /// How many quarter turns (north to east to south to west) it is from north to the way a block faces.
    static int Quarters(object said)
    {
        string facing = Said(said, "facing", "north");
        return facing == "east" ? 1 : (facing == "south" ? 2 : (facing == "west" ? 3 : 0));
    }

    static void Box(int x0, int y0, int z0, int x1, int y1, int z1, int kind)
    {
        now.Add(x0); now.Add(y0); now.Add(z0); now.Add(x1); now.Add(y1); now.Add(z1); now.Add(kind);
    }

    /// Turns the boxes made so far, about the middle of the cell: a quarter turn takes north to east.
    static void Turn(int quarters)
    {
        for (int q = 0; q < quarters; q++)
            for (int i = 0; i < now.Count; i += 7)
            {
                int x0 = now[i], z0 = now[i + 2], x1 = now[i + 3], z1 = now[i + 5];
                now[i] = 16 - z1; now[i + 2] = x0; now[i + 3] = 16 - z0; now[i + 5] = x1;
            }
    }

    /// A patch on one of the cell's six faces (see Sides), one sixteenth thick.
    static void Patch(int side, int a0, int b0, int a1, int b1, int kind)
    {
        if (side == 0) Box(a0, 0, b0, a1, 1, b1, kind);
        else if (side == 1) Box(a0, 15, b0, a1, 16, b1, kind);
        else if (side == 2) Box(a0, b0, 0, a1, b1, 1, kind);
        else if (side == 3) Box(a0, b0, 15, a1, b1, 16, kind);
        else if (side == 4) Box(0, b0, a0, 1, b1, a1, kind);
        else Box(15, b0, a0, 16, b1, a1, kind);
    }

    /// What a shaped block is made of: what the rules make of the block it is cut from (stairs of spruce:
    /// "spruce_planks"; a wall of stone bricks: "stone_bricks"), or else of its own name. Failing both it is
    /// shown as rock, and `show` says so.
    static int Made(string from, string name, ref int show)
    {
        if (from == "iron" || from == "heavy_weighted") return Blockland.Iron;
        var tries = new List<string>();
        if (Array.IndexOf(Woods, from) >= 0) tries.Add(from + "_planks");
        tries.Add(from); tries.Add(from + "s"); tries.Add(from + "_block");
        int how, made;
        foreach (string tried in tries)
        {
            made = Kinds.Plain(tried, out how);
            if (how == Kinds.Shown && made < Blockland.FirstSmall && made != Blockland.Water) return made;
        }
        made = Kinds.Plain(name, out how);
        if ((how == Kinds.Shown || how == Kinds.Whole) && made < Blockland.FirstSmall && made != Blockland.Water) return made;
        show = Kinds.Rock;
        return Blockland.Stone;
    }

    static string Less(string name, string ending) { return name.Substring(0, name.Length - ending.Length); }

    /// What a block of one of those sorts becomes: Blockland.Shaped or Blockland.Slight, with the number of
    /// its shape in `shape`; or a plain kind of block (two slabs in one cell); or -1 when no shape can be made
    /// out for it, and the rules are to say what becomes of it, as of any other block. `said`: what the
    /// world says of the block. `show`: how well it is then shown (see Kinds).
    public static int Of(int sort, string name, object said, out int shape, out int show)
    {
        shape = -1;
        show = Kinds.Shown;
        now.Clear();
        bool heavy = false;         // whether it shuts its cell off, as a whole block would
        int kind;
        switch (sort)
        {
            case Slab:
            {
                kind = Made(Less(name, "_slab"), name, ref show);
                string type = Said(said, "type", "bottom");
                if (type == "double") return kind;
                Box(0, type == "top" ? 8 : 0, 0, 16, type == "top" ? 16 : 8, 16, kind);
                heavy = true;
                break;
            }
            case Stairs:
            {
                // (worked out for stairs that face north, which is where they are highest, and then turned)
                kind = Made(Less(name, "_stairs"), name, ref show);
                bool top = Said(said, "half", "bottom") == "top";
                string form = Said(said, "shape", "straight");
                int low = top ? 0 : 8;                              // where the step's own half begins
                Box(0, top ? 8 : 0, 0, 16, top ? 16 : 8, 16, kind);
                if (form == "outer_left") Box(0, low, 0, 8, low + 8, 8, kind);
                else if (form == "outer_right") Box(8, low, 0, 16, low + 8, 8, kind);
                else
                {
                    Box(0, low, 0, 16, low + 8, 8, kind);
                    if (form == "inner_left") Box(0, low, 8, 8, low + 8, 16, kind);
                    else if (form == "inner_right") Box(8, low, 8, 16, low + 8, 16, kind);
                }
                Turn(Quarters(said));
                heavy = true;
                break;
            }
            case Wall:
            {
                kind = Made(Less(name, "_wall"), name, ref show);
                int north = Arm(said, "north"), south = Arm(said, "south"), west = Arm(said, "west"), east = Arm(said, "east");
                if (Said(said, "up", "true") == "true" || north + south + west + east == 0) Box(4, 0, 4, 12, 16, 12, kind);
                if (north != 0 && north == south) Box(5, 0, 0, 11, north, 16, kind);
                else
                {
                    if (north != 0) Box(5, 0, 0, 11, north, 8, kind);
                    if (south != 0) Box(5, 0, 8, 11, south, 16, kind);
                }
                if (west != 0 && west == east) Box(0, 0, 5, 16, west, 11, kind);
                else
                {
                    if (west != 0) Box(0, 0, 5, 8, west, 11, kind);
                    if (east != 0) Box(8, 0, 5, 16, east, 11, kind);
                }
                heavy = true;
                break;
            }
            case Fence:
            {
                kind = Made(Less(name, "_fence"), name, ref show);
                bool north = On(said, "north"), south = On(said, "south"), west = On(said, "west"), east = On(said, "east");
                Box(6, 0, 6, 10, 16, 10, kind);
                for (int rail = 6; rail <= 12; rail += 6)           // (two rails, one above the other)
                {
                    if (north && south) Box(7, rail, 0, 9, rail + 3, 16, kind);
                    else if (north) Box(7, rail, 0, 9, rail + 3, 6, kind);
                    else if (south) Box(7, rail, 10, 9, rail + 3, 16, kind);
                    if (west && east) Box(0, rail, 7, 16, rail + 3, 9, kind);
                    else if (west) Box(0, rail, 7, 6, rail + 3, 9, kind);
                    else if (east) Box(10, rail, 7, 16, rail + 3, 9, kind);
                }
                break;
            }
            case Gate:
            {
                // (worked out for a gate that faces north: it stands across, west to east, and opens northward)
                kind = Made(Less(name, "_fence_gate"), name, ref show);
                int drop = On(said, "in_wall") ? 3 : 0;
                Box(0, 5 - drop, 7, 2, 16 - drop, 9, kind); Box(14, 5 - drop, 7, 16, 16 - drop, 9, kind);
                if (On(said, "open"))
                {
                    Box(0, 6 - drop, 1, 2, 9 - drop, 7, kind); Box(0, 12 - drop, 1, 2, 15 - drop, 7, kind);
                    Box(14, 6 - drop, 1, 16, 9 - drop, 7, kind); Box(14, 12 - drop, 1, 16, 15 - drop, 7, kind);
                }
                else
                {
                    Box(2, 6 - drop, 7, 14, 9 - drop, 9, kind); Box(2, 12 - drop, 7, 14, 15 - drop, 9, kind);
                    Box(6, 9 - drop, 7, 10, 12 - drop, 9, kind);
                }
                Turn(Quarters(said));
                break;
            }
            case Pane:
            {
                kind = Blockland.Window;
                bool north = On(said, "north"), south = On(said, "south"), west = On(said, "west"), east = On(said, "east");
                if (north && south) Box(7, 0, 0, 9, 16, 16, kind);
                else if (north) Box(7, 0, 0, 9, 16, 9, kind);
                else if (south) Box(7, 0, 7, 9, 16, 16, kind);
                if (west && east) Box(0, 0, 7, 16, 16, 9, kind);
                else if (west) Box(0, 0, 7, 9, 16, 9, kind);
                else if (east) Box(7, 0, 7, 16, 16, 9, kind);
                if (now.Count == 0) Box(7, 0, 7, 9, 16, 9, kind);
                heavy = true;
                break;
            }
            case Bars:
            {
                // upright bars, with a rail along their feet and one along their tops
                kind = Blockland.Iron;
                bool north = On(said, "north"), south = On(said, "south"), west = On(said, "west"), east = On(said, "east");
                if (north || south)
                {
                    int from = north ? 0 : 8, to = south ? 16 : 8;
                    Box(7, 0, from, 9, 1, to, kind); Box(7, 15, from, 9, 16, to, kind);
                    for (int z = from + 1; z < to; z += 4) Box(7, 1, z, 9, 15, z + 2, kind);
                }
                if (west || east)
                {
                    int from = west ? 0 : 8, to = east ? 16 : 8;
                    Box(from, 0, 7, to, 1, 9, kind); Box(from, 15, 7, to, 16, 9, kind);
                    for (int x = from + 1; x < to; x += 4) Box(x, 1, 7, x + 2, 15, 9, kind);
                }
                if (now.Count == 0) Box(7, 0, 7, 9, 16, 9, kind);
                break;
            }
            case Trapdoor:
            {
                // (an open one that faces north stands along its cell's south side)
                kind = Made(Less(name, "_trapdoor"), name, ref show);
                if (On(said, "open")) { Box(0, 0, 13, 16, 16, 16, kind); Turn(Quarters(said)); }
                else if (Said(said, "half", "bottom") == "top") Box(0, 13, 0, 16, 16, 16, kind);
                else Box(0, 0, 0, 16, 3, 16, kind);
                heavy = true;
                break;
            }
            case Door:
            {
                // (worked out for a door that faces north: shut, it stands along its cell's south side; open,
                // along the side its hinge is on)
                kind = Said(said, "half", "lower") == "upper" ? Blockland.DoorHigh : Blockland.DoorLow;
                if (!On(said, "open")) Box(0, 0, 13, 16, 16, 16, kind);
                else if (Said(said, "hinge", "left") == "right") Box(13, 0, 0, 16, 16, 16, kind);
                else Box(0, 0, 0, 3, 16, 16, kind);
                Turn(Quarters(said));
                heavy = true;
                break;
            }
            case Torch:
                Box(7, 0, 7, 9, 8, 9, Blockland.Planks); Box(7, 8, 7, 9, 10, 9, Blockland.Lava);
                break;
            case WallTorch:
                // (one that faces north is fixed to the wall south of it)
                Box(7, 3, 13, 9, 11, 15, Blockland.Planks); Box(7, 11, 13, 9, 13, 15, Blockland.Lava);
                Turn(Quarters(said));
                break;
            case Lantern:
            {
                int hung = On(said, "hanging") ? 1 : 0;
                Box(5, hung, 5, 11, hung + 7, 11, Blockland.Lamp); Box(6, hung + 7, 6, 10, hung + 9, 10, Blockland.Iron);
                if (hung != 0) Box(7, 10, 7, 9, 16, 9, Blockland.Iron);
                break;
            }
            case Chain:
            {
                string along = Said(said, "axis", "y");
                if (along == "x") Box(0, 7, 7, 16, 9, 9, Blockland.Iron);
                else if (along == "z") Box(7, 7, 0, 9, 9, 16, Blockland.Iron);
                else Box(7, 0, 7, 9, 16, 9, Blockland.Iron);
                break;
            }
            case Plate:
                kind = Made(Less(name, "_pressure_plate"), name, ref show);
                Box(1, 0, 1, 15, 1, 15, kind);
                break;
            case Carpet:
                // (only the colours that one of Mundaiis' kinds comes near)
                kind = Dyed(Less(name, "_carpet"));
                if (kind < 0) return -1;
                Box(0, 0, 0, 16, 1, 16, kind);
                break;
            case Pad:
                Box(1, 0, 1, 15, 1, 15, Blockland.Leaves);
                break;
            case Ladder:
                // (one that faces north is fixed to the wall south of it)
                Box(2, 0, 15, 4, 16, 16, Blockland.Planks); Box(12, 0, 15, 14, 16, 16, Blockland.Planks);
                for (int rung = 1; rung < 16; rung += 4) Box(4, rung, 15, 12, rung + 2, 16, Blockland.Planks);
                Turn(Quarters(said));
                break;
            case Pot:
                Box(5, 0, 5, 11, 6, 11, Blockland.Roof);
                if (name != "flower_pot") Box(6, 6, 6, 10, 13, 10, Blockland.Leaves);   // (whatever grows in it)
                break;
            case Campfire:
                Box(1, 0, 0, 5, 4, 16, Blockland.Log); Box(11, 0, 0, 15, 4, 16, Blockland.Log);
                Box(0, 3, 1, 16, 7, 5, Blockland.Log); Box(0, 3, 11, 16, 7, 15, Blockland.Log);
                if (Said(said, "lit", "true") == "true") Box(5, 1, 5, 11, 10, 11, Blockland.Lava);
                break;
            case Fire:
                Box(2, 0, 2, 14, 5, 14, Blockland.Lava); Box(4, 5, 4, 12, 10, 12, Blockland.Lava); Box(6, 10, 6, 10, 14, 10, Blockland.Lava);
                break;
            case Lichen:
            case Vine:
            {
                // thin patches on whichever of the cell's faces it grows on
                kind = sort == Lichen ? Blockland.Lichen : Blockland.Leaves;
                int[] patches = sort == Lichen ? LichenPatches : VinePatches;
                for (int side = 0; side < 6; side++)
                {
                    if (!On(said, Sides[side])) continue;
                    for (int p = 0; p < patches.Length; p += 4)
                    {
                        // (laid the other way round on every other face, so that no two faces match)
                        bool flip = side % 2 == 1;
                        Patch(side, flip ? 16 - patches[p + 2] : patches[p], patches[p + 1], flip ? 16 - patches[p] : patches[p + 2], patches[p + 3], kind);
                    }
                }
                break;
            }
            case Cake:
            {
                // (one that has been eaten from is shorter, from its west side on)
                int eaten = 2 * Count(said, "bites", 0, 6);
                Box(1 + eaten, 0, 1, 15, 6, 15, Blockland.Sand); Box(1 + eaten, 6, 1, 15, 8, 15, Blockland.Snow);
                if (name != "cake")                                 // (one with a candle on it)
                {
                    Box(7, 8, 7, 9, 14, 9, Blockland.Snow);
                    if (On(said, "lit")) Box(7, 14, 7, 9, 16, 9, Blockland.Lava);
                }
                break;
            }
            case Bell:
            {
                // (worked out for a bell that faces north: on the floor it hangs from a bar that goes west to
                // east between two posts, and on a wall from a bar that comes out of the wall north of it)
                string held = Said(said, "attachment", "floor");
                if (held == "floor")
                {
                    Box(0, 0, 6, 2, 16, 10, Blockland.Stone); Box(14, 0, 6, 16, 16, 10, Blockland.Stone);
                    Box(2, 13, 7, 14, 15, 9, Blockland.Planks);
                }
                else if (held == "ceiling") Box(7, 13, 7, 9, 16, 9, Blockland.Planks);
                else Box(7, 13, 0, 9, 15, held == "double_wall" ? 16 : 13, Blockland.Planks);
                Box(5, 6, 5, 11, 13, 11, Blockland.Sand); Box(4, 4, 4, 12, 6, 12, Blockland.Sand);
                Turn(Quarters(said));
                break;
            }
            case Pickle:
            case Egg:
            {
                int[] set = sort == Pickle ? Pickles[Count(said, "pickles", 1, 4) - 1] : Eggs[Count(said, "eggs", 1, 4) - 1];
                for (int each = 0; each < set.Length; each += 6)
                    Box(set[each], set[each + 1], set[each + 2], set[each + 3], set[each + 4], set[each + 5],
                        sort == Pickle ? Blockland.Turf : Blockland.Sand);
                break;
            }
            case Bed:
            {
                // (worked out for a bed whose head is to the north: a blanket on four legs, with a pillow at its head)
                kind = Dyed(Less(name, "_bed"));
                if (kind < 0) kind = Blockland.Roof;
                if (Said(said, "part", "foot") == "head")
                {
                    Box(0, 3, 0, 16, 9, 7, Blockland.Snow); Box(0, 3, 7, 16, 9, 16, kind);
                    Box(0, 0, 0, 3, 3, 3, Blockland.Planks); Box(13, 0, 0, 16, 3, 3, Blockland.Planks);
                }
                else
                {
                    Box(0, 3, 0, 16, 9, 16, kind);
                    Box(0, 0, 13, 3, 3, 16, Blockland.Planks); Box(13, 0, 13, 16, 3, 16, Blockland.Planks);
                }
                Turn(Quarters(said));
                break;
            }
        }
        if (now.Count == 0 || now.Count / 7 > Blockland.MostBoxes) return -1;

        // into the land's own directions: its x is the game's way to the right of the eye, its z the way forward
        var bytes = new byte[now.Count];
        var key = new StringBuilder(now.Count);
        for (int i = 0; i < now.Count; i += 7)
        {
            int ax = now[i] - 8, az = now[i + 2] - 8, bx = now[i + 3] - 8, bz = now[i + 5] - 8;
            int a = ax * rightX + az * rightZ + 8, b = bx * rightX + bz * rightZ + 8;
            int c = ax * forwardX + az * forwardZ + 8, d = bx * forwardX + bz * forwardZ + 8;
            bytes[i] = (byte)Math.Min(a, b); bytes[i + 3] = (byte)Math.Max(a, b);
            bytes[i + 1] = (byte)now[i + 1]; bytes[i + 4] = (byte)now[i + 4];
            bytes[i + 2] = (byte)Math.Min(c, d); bytes[i + 5] = (byte)Math.Max(c, d);
            bytes[i + 6] = (byte)now[i + 6];
        }
        foreach (byte one in bytes) key.Append((char)one);
        int number;
        if (!numberOf.TryGetValue(key.ToString(), out number))
        {
            if (All.Count >= ushort.MaxValue) return -1;            // (more shapes than can be numbered: never, in practice)
            number = All.Count;
            All.Add(bytes);
            numberOf[key.ToString()] = number;
        }
        shape = number;
        return heavy ? Blockland.Shaped : Blockland.Slight;
    }
}

// Something the person running the tool can put right: said in plain words, and nothing more.
sealed class Trouble : Exception
{
    public Trouble(string message) : base(message) { }
}

/// One of the worlds in Minecraft's saves folder.
sealed class Save
{
    public string Folder, Name, Version;
    public DateTime Played;                             // when it was last played
    public Dictionary<string, object> Data;             // what its level.dat says

    public static Save Open(string folder)
    {
        string file = Path.Combine(folder, "level.dat");
        if (!File.Exists(file)) return null;
        try
        {
            byte[] packed = Nbt.File(file);
            var data = Nbt.At(Nbt.Read(Nbt.Gunzip(packed, 0, packed.Length)), "Data") as Dictionary<string, object>;
            if (data == null) return null;
            var save = new Save();
            save.Folder = folder;
            save.Data = data;
            save.Name = Nbt.TextAt(data, "LevelName") ?? Path.GetFileName(folder);
            save.Version = Nbt.TextAt(Nbt.At(data, "Version"), "Name") ?? "?";
            object played = Nbt.At(data, "LastPlayed");
            save.Played = played is long ? new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds((long)played).ToLocalTime()
                : System.IO.File.GetLastWriteTime(file);
            return save;
        }
        catch (Exception) { return null; }              // (not a world this tool can read)
    }
}

static class ImportWorld
{
    const int SX = Blockland.SizeX, SY = Blockland.SizeY, SZ = Blockland.SizeZ, Slab = SX * SZ;
    const int EyeCellX = SX / 2, EyeCellZ = 30;     // which cell of the box the eye is in (as in the land Mundaiis draws itself)
    const int Lowest = -64, Deep = 384;             // a Minecraft world's lowest layer, and how many layers it has
    const double EyeHeight = 1.62;                  // a player's eyes above their feet
    const float EdgeMist = 48f;                     // within this many blocks of its edges the land melts into the mist

    static readonly string[] Options = { "saves", "out", "x", "y", "z", "facing", "tilt", "show" };
    static readonly string[] Facings = { "south", "west", "north", "east" };    // (a quarter turn each, Minecraft's way of counting)

    // The box, laid over the world: forward and right in Minecraft's x and z, and where its corner is...
    static int fx, fz, rx, rz, offX, offZ;
    static int x0, x1, z0, z1;                      // ...and the part of the world it covers
    // Everything the world has in the box's columns, over the world's whole height: what it becomes (see
    // Kinds), and which Minecraft block it was (a number into `blocks`). In the land's own order: layer
    // by layer upwards, each layer row by row forwards, each row left to right.
    static byte[] made;
    static ushort[] was;
    static bool[] have;                             // the columns the world has anything for at all
    static readonly List<string> blocks = new List<string>();
    static readonly List<int> blockShows = new List<int>();     // how well each of them is shown (see Kinds)
    static readonly Dictionary<string, int> blockOf = new Dictionary<string, int>();
    static readonly Dictionary<string, int> stateOf = new Dictionary<string, int>();     // a block and what is said of it: its place in the two lists below
    static readonly List<int> stateMade = new List<int>(), stateBlock = new List<int>();
    static readonly List<int> stateShape = new List<int>();     // ...and, for a shaped block, the number of its shape (see Shapes)
    static readonly Dictionary<int, int> shapeAt = new Dictionary<int, int>();          // each shaped block's shape, by its place in `made`
    static int unfinished, damaged, tooOld, packedOddly;        // pieces of the world that could not be taken

    /// What it answers with: 0 when the land was written (or the worlds listed) and 1 when not, and 16 more
    /// than that when the window it wrote in was opened for this run alone (see OwnWindow). The script
    /// that runs this (tools\import-world.cmd) then keeps that window open until a key is pressed.
    const int OwnWindowMark = 16;

    static int Main(string[] args)
    {
        int own = OwnWindow() ? OwnWindowMark : 0;
        try
        {
            Run(args);
            return own;
        }
        catch (Trouble trouble)
        {
            Console.WriteLine();
            Console.WriteLine(trouble.Message);
        }
        catch (Exception e)
        {
            Console.WriteLine();
            Console.WriteLine("Something went wrong that this tool did not expect:");
            Console.WriteLine(e);
        }
        return own + 1;
    }

    /// Whether the window this writes in was opened for this run alone: the tool was started with a double
    /// click and not from a prompt, so the window would close, report and all, the moment the tool is done.
    /// Told by the cursor, which is still in the window's top left corner: a prompt would have left it
    /// further down. (Never so when what is written goes somewhere other than a window.)
    static bool OwnWindow()
    {
        try { return !Console.IsOutputRedirected && !Console.IsInputRedirected && Console.CursorLeft == 0 && Console.CursorTop == 0; }
        catch (Exception) { return false; }
    }

    static string Count(long n) { return n.ToString("N0", CultureInfo.InvariantCulture); }

    static double Number(Dictionary<string, string> options, string name)
    {
        double v;
        if (!double.TryParse(options[name].Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || Math.Abs(v) > 3e7)
            throw new Trouble(name + "=" + options[name] + " is not a number this tool can use.");
        return v;
    }

    /// The world that is meant: the one played last, or the one whose name (or folder) was given, or else
    /// the only one whose name has what was given in it.
    static Save Pick(List<Save> worlds, string wanted)
    {
        if (wanted.Length == 0) return worlds[0];
        StringComparison loose = StringComparison.OrdinalIgnoreCase;
        List<Save> fit = worlds.FindAll(w => string.Equals(w.Name, wanted, loose) || string.Equals(Path.GetFileName(w.Folder), wanted, loose));
        if (fit.Count > 0) return fit[0];
        fit = worlds.FindAll(w => w.Name.IndexOf(wanted, loose) >= 0 || Path.GetFileName(w.Folder).IndexOf(wanted, loose) >= 0);
        if (fit.Count == 1) return fit[0];
        if (fit.Count == 0) throw new Trouble("There is no world called \"" + wanted + "\". To see the ones there are: tools\\import-world.cmd list");
        throw new Trouble("More than one world has \"" + wanted + "\" in its name: " + string.Join(", ", fit.ConvertAll(w => "\"" + w.Name + "\"").ToArray()) + ". Give the whole name.");
    }

    /// Where the player stands and which way they look, as the world last saved it.
    static bool Player(Save world, out double[] stands, out double[] looks, out string where)
    {
        object player = Nbt.At(world.Data, "Player");
        if (player == null)
        {
            // (newer worlds keep each player in a file of their own: the one written last is taken)
            string newest = null;
            DateTime written = DateTime.MinValue;
            foreach (string sub in new[] { @"players\data", "playerdata" })
            {
                string folder = Path.Combine(world.Folder, sub);
                if (!Directory.Exists(folder)) continue;
                foreach (string file in Directory.GetFiles(folder, "*.dat"))
                {
                    if (!file.EndsWith(".dat", StringComparison.OrdinalIgnoreCase)) continue;
                    DateTime at = File.GetLastWriteTimeUtc(file);
                    if (at > written) { written = at; newest = file; }
                }
            }
            if (newest != null)
            {
                try
                {
                    byte[] packed = Nbt.File(newest);
                    player = Nbt.Read(Nbt.Gunzip(packed, 0, packed.Length));
                }
                catch (Exception) { }
            }
        }
        stands = Nbt.Numbers(Nbt.At(player, "Pos"));
        looks = Nbt.Numbers(Nbt.At(player, "Rotation"));
        where = Nbt.TextAt(player, "Dimension") ?? "minecraft:overworld";
        return stands != null && stands.Length == 3 && looks != null && looks.Length == 2
            && !double.IsNaN(stands[0] + stands[1] + stands[2] + looks[0] + looks[1]);
    }

    // ------------------------------------------------------------------ reading the world

    /// The Minecraft block (its x and z) that a column of the box is.
    static void Block(int cx, int cz, out int x, out int z)
    {
        int a = (rx + rz < 0 ? cx + 1 : cx) - offX, b = (fx + fz < 0 ? cz + 1 : cz) - offZ;
        x = a * rx + b * fx;
        z = a * rz + b * fz;
    }

    /// Takes in every piece of the world (a "chunk": sixteen blocks square, the whole height) that the box
    /// touches. The pieces are kept, a thousand to a file, in the world's region folder.
    static void ReadWorld(string folder)
    {
        string regions = Path.Combine(folder, @"dimensions\minecraft\overworld\region");
        if (!Directory.Exists(regions)) regions = Path.Combine(folder, "region");
        if (!Directory.Exists(regions)) throw new Trouble("This world has no overworld that this tool can find (no region folder).");
        made = new byte[Deep * Slab];
        was = new ushort[Deep * Slab];
        have = new bool[Slab];
        for (int i = 0; i < made.Length; i++) made[i] = Kinds.Empty;
        blocks.Add("");                                 // (number 0: nothing noted)
        blockShows.Add(Kinds.Nothing);
        var files = new Dictionary<long, FileStream>();
        try
        {
            for (int pz = z0 >> 4; pz <= z1 >> 4; pz++)
                for (int px = x0 >> 4; px <= x1 >> 4; px++)
                {
                    try
                    {
                        Dictionary<string, object> piece = Piece(files, regions, px, pz);
                        if (piece != null) Take(piece, px, pz);
                    }
                    catch (Trouble) { throw; }
                    catch (Exception) { damaged++; }
                }
        }
        finally
        {
            foreach (FileStream file in files.Values)
                if (file != null) file.Dispose();
        }
    }

    static void Fill(Stream from, byte[] into, int n)
    {
        for (int done = 0; done < n; )
        {
            int got = from.Read(into, done, n - done);
            if (got <= 0) throw new EndOfStreamException();
            done += got;
        }
    }

    /// One piece of the world, unpacked, or null if the world has none there.
    static Dictionary<string, object> Piece(Dictionary<long, FileStream> files, string regions, int px, int pz)
    {
        long key = ((long)(px >> 5) << 32) ^ (uint)(pz >> 5);
        FileStream file;
        if (!files.TryGetValue(key, out file))
        {
            string path = Path.Combine(regions, "r." + (px >> 5) + "." + (pz >> 5) + ".mca");
            file = File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete) : null;
            files[key] = file;
        }
        if (file == null || file.Length < 8192) return null;
        // the file begins with a list of where each of its pieces is: three bytes of place, one of length
        byte[] head = new byte[5];
        file.Position = 4 * ((px & 31) + ((pz & 31) << 5));
        Fill(file, head, 4);
        long at = ((head[0] << 16) | (head[1] << 8) | head[2]) * 4096L;
        if (at == 0 || head[3] == 0 || at + 5 > file.Length) return null;
        // the piece itself: how long it is, how it is packed, and then it
        file.Position = at;
        Fill(file, head, 5);
        int n = ((head[0] << 24) | (head[1] << 16) | (head[2] << 8) | head[3]) - 1, packing = head[4];
        byte[] data;
        if ((packing & 128) != 0)
        {
            // (too large a piece for the region file: it has a file of its own beside it)
            string own = Path.Combine(regions, "c." + px + "." + pz + ".mcc");
            if (!File.Exists(own)) return null;
            data = Nbt.File(own);
            n = data.Length;
            packing &= 127;
        }
        else
        {
            if (n <= 0 || at + 5 + n > file.Length) { damaged++; return null; }
            data = new byte[n];
            Fill(file, data, n);
        }
        if (packing == 2) data = Nbt.Inflate(data, 0, n);
        else if (packing == 1) data = Nbt.Gunzip(data, 0, n);
        else if (packing != 3) { packedOddly++; return null; }
        return Nbt.Read(data);
    }

    /// What one entry of a piece's list of blocks is, however this version of the game wrote it down: the
    /// bare name; the name under ""; {Name, Properties}; or {id, properties}. Gives its place in the lists
    /// of states (what it becomes, which block it was).
    static int State(object entry)
    {
        string name = entry as string;
        object said = null;
        if (name == null)
        {
            object inner = Nbt.At(entry, "");
            if (inner != null) return State(inner);
            name = Nbt.TextAt(entry, "Name");
            said = Nbt.At(entry, "Properties");
            if (name == null)
            {
                name = Nbt.TextAt(entry, "id");
                said = Nbt.At(entry, "properties");
            }
            if (name == null) name = "minecraft:air";
        }
        string layers = Nbt.TextAt(said, "layers"), half = Nbt.TextAt(said, "half"), waterlogged = Nbt.TextAt(said, "waterlogged");
        string key = name + "|" + layers + "|" + half + "|" + waterlogged;
        string bare = name.Substring(name.IndexOf(':') + 1);
        int sort = Shapes.Sort(bare);
        var all = said as Dictionary<string, object>;
        if (sort != Shapes.None && all != null)
        {
            // (a shaped block: everything said of it matters, which way it faces and what it joins on to)
            var whole = new StringBuilder(name);
            foreach (KeyValuePair<string, object> one in all) whole.Append('|').Append(one.Key).Append('=').Append(one.Value);
            key = whole.ToString();
        }
        int state;
        if (stateOf.TryGetValue(key, out state)) return state;
        int show = Kinds.Shown, block, shape = -1, becomes = -1;
        if (sort != Shapes.None)
        {
            becomes = Shapes.Of(sort, bare, said, out shape, out show);
            if (becomes == Blockland.Slight && waterlogged == "true")
            {
                // (a slight thing standing in water: the water is shown, and not it)
                becomes = Blockland.Water; shape = -1; show = Kinds.LeftOut;
            }
        }
        if (becomes < 0) becomes = Kinds.Of(name, layers, half, waterlogged, out show);
        if (!blockOf.TryGetValue(name, out block))
        {
            block = blocks.Count;
            if (block > ushort.MaxValue) block = 0;     // (more kinds of block than can be noted: never, in practice)
            else
            {
                blocks.Add(name.StartsWith("minecraft:") ? name.Substring(10) : name);
                blockShows.Add(show);
            }
            blockOf[name] = block;
        }
        state = stateMade.Count;
        stateMade.Add(becomes);
        stateShape.Add(shape);
        stateBlock.Add(show == Kinds.Nothing ? 0 : block);
        stateOf[key] = state;
        return state;
    }

    static readonly int[] column = new int[256];        // for each column of a piece: where it goes in the box, or -1
    static readonly bool[] oddSpot = new bool[256];     // ...and one of two answers that depends only on where it is in the world
    static int[] states = new int[64];

    /// Puts a piece of the world into the box: each of its sections (sixteen layers) is a list of the
    /// blocks found in it and, for each of its 4096 cells, a number into that list, packed into longs.
    static void Take(Dictionary<string, object> piece, int px, int pz)
    {
        var sections = Nbt.At(piece, "sections") as List<object>;
        if (sections == null)
        {
            if (Nbt.At(piece, "Level") != null) tooOld++; else unfinished++;
            return;
        }
        string status = Nbt.TextAt(piece, "Status");
        if (status != "minecraft:full" && status != "full") { unfinished++; return; }

        bool any = false;
        for (int lz = 0, c = 0; lz < 16; lz++)
            for (int lx = 0; lx < 16; lx++, c++)
            {
                int x = (px << 4) + lx, z = (pz << 4) + lz;
                int a = x * rx + z * rz + offX, b = x * fx + z * fz + offZ;
                if (rx + rz < 0) a--;                   // (an axis that runs backwards: the cell is the one before)
                if (fx + fz < 0) b--;
                bool inside = (uint)a < SX && (uint)b < SZ;
                column[c] = inside ? b * SX + a : -1;
                oddSpot[c] = (((((long)x * 73856093L) ^ ((long)z * 19349663L)) & 0xFFFFFFFFL) >> 7 & 1) != 0;
                if (inside) { have[b * SX + a] = true; any = true; }
            }
        if (!any) return;

        foreach (object section in sections)
        {
            object height = Nbt.At(section, "Y");
            if (height == null) continue;
            int low = (int)Nbt.Number(height) * 16 - Lowest;        // its lowest layer, counted from the world's lowest
            if (low < 0 || low + 16 > Deep) continue;
            object kept = Nbt.At(section, "block_states");
            var list = Nbt.At(kept, "palette") as List<object>;
            if (list == null || list.Count == 0) continue;
            int n = list.Count;
            if (states.Length < n) states = new int[n * 2];
            for (int k = 0; k < n; k++) states[k] = State(list[k]);
            long[] data = Nbt.At(kept, "data") as long[];
            if (data == null || data.Length == 0)
            {
                // all one block
                if (stateMade[states[0]] == Kinds.Empty && stateBlock[states[0]] == 0) continue;
                for (int y = 0; y < 16; y++)
                    for (int c = 0; c < 256; c++)
                        if (column[c] >= 0) Put((low + y) * Slab + column[c], states[0], oddSpot[c]);
                continue;
            }
            int bits = 4;
            while ((1 << bits) < n) bits++;
            if ((long)data.Length * (64 / bits) < 4096) { damaged++; continue; }
            ulong mask = (1UL << bits) - 1, word = (ulong)data[0];
            for (int y = 0, at = 0, shift = 0; y < 16; y++)
                for (int c = 0; c < 256; c++)
                {
                    int k = (int)((word >> shift) & mask);
                    shift += bits;
                    if (shift + bits > 64)              // (a number never runs over from one long into the next)
                    {
                        shift = 0;
                        if (++at < data.Length) word = (ulong)data[at];
                    }
                    if (column[c] >= 0 && k < n) Put((low + y) * Slab + column[c], states[k], oddSpot[c]);
                }
        }
    }

    static void Put(int cell, int state, bool odd)
    {
        int becomes = stateMade[state];
        // tufts of two sorts, and wildflowers of two colours, by where they stand
        if (becomes == Kinds.Tuft) becomes = odd ? Blockland.TuftA : Blockland.TuftB;
        else if (becomes == Kinds.Wild) becomes = odd ? Blockland.FlowerYellow : Blockland.FlowerWhite;
        made[cell] = (byte)becomes;
        was[cell] = (ushort)stateBlock[state];
        if (stateShape[state] >= 0) shapeAt[cell] = stateShape[state];
    }

    /// What only the land as a whole can settle: a layer of snow turns the block it lies on to snow; and a
    /// small thing with nothing to stand on is left out (canes stand on canes).
    static void Settle()
    {
        for (int i = Slab; i < made.Length; i++)
            if (made[i] == Kinds.SnowLayer)
            {
                int under = made[i - Slab];
                if (under < Blockland.FirstSmall && under != Blockland.Water) made[i - Slab] = Blockland.Snow;
            }
        for (int i = 0; i < made.Length; i++)
        {
            int m = made[i];
            if (m == Kinds.SnowLayer) made[i] = Kinds.Empty;
            else if (Kinds.Small(m))
            {
                int under = i >= Slab ? made[i - Slab] : Kinds.Empty;
                if (under == Blockland.Water || (under >= Blockland.FirstSmall && !(m == Blockland.Cane && under == Blockland.Cane)))
                    made[i] = Kinds.Empty;
            }
        }
    }

    // ------------------------------------------------------------------ the whole of it, step by step

    static void Run(string[] args)
    {
        var options = new Dictionary<string, string>();
        string wanted = "";
        bool list = false;
        foreach (string arg in args)
        {
            int eq = arg.IndexOf('=');
            if (eq > 0)
            {
                string name = arg.Substring(0, eq).ToLowerInvariant();
                if (Array.IndexOf(Options, name) < 0)
                    throw new Trouble("\"" + name + "\" is not something this tool can be told. It knows: " + string.Join(", ", Options) + ".");
                options[name] = arg.Substring(eq + 1);
            }
            else if (arg.ToLowerInvariant() == "list") list = true;
            else wanted = (wanted + " " + arg).Trim();
        }

        // which world
        string saves = options.ContainsKey("saves") ? options["saves"]
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "saves");
        if (!Directory.Exists(saves))
            throw new Trouble("There is no folder " + saves + "\r\nIf Minecraft keeps its worlds somewhere else, say where: saves=<folder>");
        var worlds = new List<Save>();
        foreach (string folder in Directory.GetDirectories(saves))
        {
            Save save = Save.Open(folder);
            if (save != null) worlds.Add(save);
        }
        if (worlds.Count == 0) throw new Trouble("There are no Minecraft worlds in " + saves);
        worlds.Sort((a, b) => b.Played.CompareTo(a.Played));
        if (list)
        {
            Console.WriteLine("The worlds in " + saves + " (the one played last comes first):");
            foreach (Save save in worlds)
                Console.WriteLine("  " + save.Name.PadRight(30) + "  Minecraft " + save.Version.PadRight(10) + "  played " + save.Played.ToString("yyyy-MM-dd HH:mm"));
            return;
        }
        Save world = Pick(worlds, wanted);

        // where the picture is taken from, and which way it looks
        double[] stands, looks;
        string where;
        bool known = Player(world, out stands, out looks, out where);
        double x, z, feet = double.NaN, yaw = 0.0, tilt = 4.0;
        if (options.ContainsKey("x") || options.ContainsKey("z"))
        {
            if (!options.ContainsKey("x") || !options.ContainsKey("z"))
                throw new Trouble("x and z go together: give both. (And y, the height of the feet: without it, the eye stands on the ground there.)");
            x = Number(options, "x");
            z = Number(options, "z");
            if (x == Math.Floor(x)) x += 0.5;                               // (a whole number names a block: its middle is meant)
            if (z == Math.Floor(z)) z += 0.5;
        }
        else
        {
            if (!known)
                throw new Trouble("This world does not say where its player stands. Say where the picture is to be taken from:\r\n  x=<n> y=<n> z=<n> facing=<north, east, south or west>");
            if (where != "minecraft:overworld")
                throw new Trouble("The player was last in " + where + ", not in the overworld. Go back to the overworld, save and quit, and run this again\r\n(or say where the picture is to be taken from: x=<n> y=<n> z=<n>).");
            x = stands[0]; feet = stands[1]; z = stands[2];
            yaw = looks[0];
            tilt = Math.Max(-30.0, Math.Min(30.0, -looks[1]));              // (Minecraft counts looking down as more)
        }
        if (options.ContainsKey("y")) feet = Number(options, "y");
        if (options.ContainsKey("tilt")) tilt = Number(options, "tilt");
        if (Math.Abs(tilt) > 40.0) throw new Trouble("tilt is how many degrees up from level the picture looks (less than 0: down). It goes from -40 to 40.");
        int quarter = (((int)Math.Round(yaw / 90.0) % 4) + 4) % 4;         // Minecraft's way: 0 is south, a quarter turn on is west, then north, east
        if (options.ContainsKey("facing"))
        {
            quarter = Array.IndexOf(Facings, options["facing"].ToLowerInvariant());
            if (quarter < 0) throw new Trouble("facing is one of: north, east, south, west.");
        }

        // The box. Mundaiis looks along its z, with x to the right: so the world is turned (by quarter
        // turns only: blocks stay blocks) until the way the eye faces is the box's z.
        fx = new[] { 0, -1, 0, 1 }[quarter];
        fz = new[] { 1, 0, -1, 0 }[quarter];
        rx = -fz;
        rz = fx;
        double across = x * rx + z * rz, along = x * fx + z * fz;          // where the eye is, the box's two ways
        offX = EyeCellX - (int)Math.Floor(across);
        offZ = EyeCellZ - (int)Math.Floor(along);
        double eyeX = across + offX, eyeZ = along + offZ;
        int ax, az, bx, bz;
        Block(0, 0, out ax, out az);
        Block(SX - 1, SZ - 1, out bx, out bz);
        x0 = Math.Min(ax, bx); x1 = Math.Max(ax, bx);
        z0 = Math.Min(az, bz); z1 = Math.Max(az, bz);

        Console.WriteLine("Reading \"" + world.Name + "\" (Minecraft " + world.Version + ")...");
        Shapes.Turned(rx, rz, fx, fz);
        ReadWorld(world.Folder);
        int there = 0;
        foreach (bool has in have)
            if (has) there++;
        string place = "x " + Math.Floor(x) + ", z " + Math.Floor(z);
        if (there == 0 && tooOld > 0)
            throw new Trouble("This world was last saved by a Minecraft older than 1.18, which kept its blocks another way.\r\nOpen it once in a newer Minecraft, save and quit, and run this again.");
        if (there == 0 || !have[EyeCellZ * SX + EyeCellX])
            throw new Trouble("The world has nothing at " + place + ": the game has not made that part of it yet.");
        Settle();

        if (double.IsNaN(feet))
        {
            // (no height given: standing on the ground there, or on the water; not up in a tree)
            int at = EyeCellZ * SX + EyeCellX, y = Deep - 1;
            while (y >= 0 && made[y * Slab + at] != Blockland.Water && !Ground(made[y * Slab + at])) y--;
            feet = y + 1 + Lowest;
        }

        // How high the box sits: low enough for the lowest ground in it (though not for more than ten
        // blocks' depth of water, or of anything else that is not ground), and high enough for the eye.
        int lowestNeed = int.MaxValue, lowestGround = int.MaxValue, highest = 0;
        int[] top = new int[Slab], need = new int[Slab];
        for (int c = 0; c < Slab; c++)
        {
            if (!have[c]) continue;
            int t = Deep - 1;
            while (t > 0 && made[t * Slab + c] == Kinds.Empty) t--;
            int g = t;
            while (g > 0 && !Ground(made[g * Slab + c])) g--;
            top[c] = t;
            need[c] = Math.Max(g, t - 10);
            if (need[c] < lowestNeed) lowestNeed = need[c];
            if (g < lowestGround) lowestGround = g;
            if (t > highest) highest = t;
        }
        double eyeY = feet + EyeHeight - Lowest;                            // the eye's height, counted from the world's lowest layer
        int bottom = Math.Max(0, lowestNeed - 2);
        if (eyeY - bottom > SY - 3) bottom = (int)Math.Ceiling(eyeY - (SY - 3));
        if (eyeY - bottom < 2.0) bottom = (int)Math.Floor(eyeY) - 2;
        double eyeUp = eyeY - bottom;                                       // ...and counted from the box's
        int cutOff = 0, sunk = 0;
        for (int c = 0; c < Slab; c++)
        {
            if (!have[c]) continue;
            if (top[c] > bottom + SY - 2) cutOff++;
            if (need[c] < bottom) sunk++;
        }

        // the box's cells: 0 for an empty one, or else Solid + what the block is made of; and, for the
        // shaped blocks among them, which shape each has
        byte[] cells = new byte[SY * Slab];
        var shapes = new Dictionary<int, int>();
        for (int y = 0; y < SY - 1; y++)                                    // (the topmost layer stays empty)
        {
            int from = (bottom + y) * Slab, to = y * Slab;
            if (bottom + y < 0 || bottom + y >= Deep) continue;
            for (int c = 0; c < Slab; c++)
            {
                int m = made[from + c];
                if (m == Kinds.Empty) continue;
                if (m >= Blockland.Slight && m <= Blockland.Shaped)
                {
                    int shape;
                    if (!shapeAt.TryGetValue(from + c, out shape)) continue;
                    shapes[to + c] = shape;
                }
                cells[to + c] = (byte)(Blockland.Solid + m);
            }
        }
        for (int c = 0; c < Slab; c++)                                      // (and the lowest is whole)
        {
            int v = cells[c];
            if (v == 0 || v == Blockland.Solid + Blockland.Water || v >= Blockland.Solid + Blockland.FirstSmall) cells[c] = Blockland.Solid + Blockland.Dirt;
        }

        // The land's own numbers. Where the morning mist lies: on the water, if there is water to speak
        // of, and else in the land's lowest tenth. How high the ground is taken to be past the far edge:
        // as it mostly is along that edge.
        int[] tops = new int[Slab];
        int[] levels = new int[SY];
        long wet = 0;
        var heights = new List<int>();
        for (int c = 0; c < Slab; c++)
        {
            int t = SY - 2;
            while (t > 0 && cells[t * Slab + c] == 0) t--;
            tops[c] = t;
            if (have[c]) heights.Add(t);
            for (int y = t; y >= 0; y--)
                if (cells[y * Slab + c] == Blockland.Solid + Blockland.Water && cells[(y + 1) * Slab + c] != Blockland.Solid + Blockland.Water) { levels[y]++; wet++; }
        }
        double mist;
        if (wet > 0.02 * Slab)
        {
            int most = 0;
            for (int y = 1; y < SY; y++)
                if (levels[y] > levels[most]) most = y;
            mist = most;
        }
        else
        {
            heights.Sort();
            double at = 0.1 * (heights.Count - 1);
            int below = (int)Math.Floor(at);
            mist = heights[below] + (below + 1 < heights.Count ? (heights[below + 1] - heights[below]) * (at - below) : 0.0);
        }
        var rim = new List<int>();
        for (int cx = 0; cx < SX; cx++) Note(rim, tops, (SZ - 1) * SX + cx);
        for (int cz = 200; cz < SZ; cz++) Note(rim, tops, cz * SX);
        for (int cz = 200; cz < SZ; cz++) Note(rim, tops, cz * SX + SX - 1);
        if (rim.Count == 0) rim = heights;
        rim.Sort();
        int farLevel = rim.Count % 2 == 1 ? rim[rim.Count / 2] : (int)((rim[rim.Count / 2 - 1] + rim[rim.Count / 2]) / 2.0);

        // what the game has not made yet is shown as level ground, at that height
        for (int c = 0; c < Slab; c++)
        {
            if (have[c]) continue;
            for (int y = 0; y < farLevel; y++) cells[y * Slab + c] = Blockland.Solid + Blockland.Dirt;
            cells[farLevel * Slab + c] = Blockland.Solid + Blockland.Grass;
        }

        if (!(eyeUp >= 1.0 && eyeUp < SY - 1))
            throw new Trouble("The eye would be at y " + (feet + EyeHeight).ToString("0.#", CultureInfo.InvariantCulture) + ", which is outside what Mundaiis' box can hold of this world.");
        int eyeCell = ((int)eyeUp * SZ + EyeCellZ) * SX + EyeCellX;
        int atEye = cells[eyeCell];
        cells[eyeCell] = 0;                                                 // (the eye is never inside a block)

        Reach(cells, eyeCell);                                              // (what can be seen at all: the report counts only that)

        // the file
        string safe = world.Name;
        foreach (char bad in Path.GetInvalidFileNameChars()) safe = safe.Replace(bad, '_');
        if (safe.Trim().Length == 0) safe = "world";
        string path = options.ContainsKey("out") ? options["out"] : Path.Combine("assets", "lands", safe.Trim() + ".land");
        long size = Write(path, cells, shapes, eyeX, eyeUp, eyeZ, tilt, farLevel, mist);

        // what was done, in plain words
        Console.WriteLine();
        Console.WriteLine("The picture is taken from x " + One(x) + ", y " + One(feet + EyeHeight) + ", z " + One(z) + " (the eye), facing " + Facings[quarter] + ", looking "
            + (tilt == 0.0 ? "level." : One(Math.Abs(tilt)) + (tilt > 0.0 ? " degrees up." : " degrees down.")));
        Console.WriteLine("The piece of the world in it: x " + x0 + " to " + x1 + ", z " + z0 + " to " + z1 + ", y " + (bottom + Lowest) + " to " + (bottom + Lowest + SY - 2) + ".");
        if (cutOff > 0) Console.WriteLine("  " + Share(cutOff) + " of it stands higher than that, and is cut off flat at the top.");
        if (sunk > 0) Console.WriteLine("  " + Share(sunk) + " of it lies lower than that: there the ground is shown at y " + (bottom + Lowest) + ".");
        if (there < Slab)
        {
            Console.WriteLine("  " + Share(Slab - there) + " of it the game has not made yet (nobody has been near enough to it): that part is shown as level grass.");
            Console.WriteLine("  To have it in the picture, walk or fly over there in the game, save and quit, and run this again.");
        }
        if (damaged > 0) Console.WriteLine("  " + damaged + " pieces of the world could not be read, and are left out.");
        if (packedOddly > 0) Console.WriteLine("  " + packedOddly + " pieces of the world are packed in a way this tool does not read, and are left out.");
        if (tooOld > 0 && there > 0) Console.WriteLine("  " + tooOld + " pieces of the world are as a Minecraft older than 1.18 left them, and are left out.");
        if (atEye != 0)
        {
            string name = blocks[was[(bottom + (int)eyeUp) * Slab + EyeCellZ * SX + EyeCellX]];
            Console.WriteLine("  Where the eye is, there is a block" + (name.Length > 0 ? " (" + name + ")" : "") + ". Mundaiis takes that one away, but the view may still be shut in.");
        }
        Console.WriteLine("Wrote " + path + " (" + Count((size + 512) / 1024) + " KB).");

        // which blocks are not shown as the game shows them: only those that can be seen from somewhere
        long[] seen = new long[blocks.Count];
        bool some = false;
        for (int y = 0; y < SY - 1; y++)
        {
            if (bottom + y < 0 || bottom + y >= Deep) continue;
            for (int c = 0; c < Slab; c++)
            {
                int block = was[(bottom + y) * Slab + c];
                if (block == 0 || blockShows[block] == Kinds.Shown) continue;
                int i = y * Slab + c;
                if (reach[i] == 0 && !Faces(i)) continue;
                seen[block]++;
                some = true;
            }
        }
        if (some)
        {
            Console.WriteLine();
            Console.WriteLine("Not quite as the game shows them (and how many of each can be seen):");
            Tell("  Shown as plain rock, Mundaiis having no picture of its own for them yet:", seen, Kinds.Rock);
            Tell("  Shown as whole blocks, where the game gives them a slighter shape:", seen, Kinds.Whole);
            Tell("  Left out, being too slight to show:", seen, Kinds.LeftOut);
        }

        // and a look at it
        string app = Path.GetFullPath("Mundaiis.exe");
        string full = Path.GetFullPath(path);
        Console.WriteLine();
        if (!File.Exists(app)) Console.WriteLine("To see it, build Mundaiis (build.cmd), and then:  Mundaiis.exe --preview \"" + path + "\"");
        else
        {
            Console.WriteLine("To see it:  Mundaiis.exe --preview \"" + path + "\"");
            if (!(options.ContainsKey("show") && options["show"].ToLowerInvariant() == "no"))
            {
                Console.WriteLine("(Opening it now. Space stops the clock, the arrow keys move the time, Esc closes.)");
                Process.Start(app, "--preview \"" + full + "\"");
            }
        }
        // (a land in assets\lands is one of the scenes Mundaiis offers: see src\Scenes.cs)
        if (string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(Path.Combine("assets", "lands")), StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine();
            Console.WriteLine("To have it on the desktop: pick \"" + Path.GetFileNameWithoutExtension(full) + "\" in Mundaiis' menu, under Living wallpaper.");
            Console.WriteLine("(build.cmd packs the lands of assets\\lands into Mundaiis.exe, so that whoever downloads it has them too.)");
        }
    }

    static string One(double v) { return v.ToString("0.#", CultureInfo.InvariantCulture); }

    /// How much of the box so many of its columns are, in words.
    static string Share(int columns)
    {
        double percent = 100.0 * columns / Slab;
        return percent < 1.0 ? "Less than 1%" : Math.Round(percent) + "%";
    }

    /// Whether a block is the ground itself: not water, nor a tree, nor a small thing standing on it.
    static bool Ground(int m)
    {
        return m < Blockland.FirstSmall && m != Blockland.Water && m != Blockland.Leaves && m != Blockland.PineLeaves
            && m != Blockland.Log && m != Blockland.PineLog;
    }

    static void Note(List<int> rim, int[] tops, int c)
    {
        if (have[c]) rim.Add(tops[c]);
    }

    /// The names, most seen first, of the blocks that are shown in one way.
    static void Tell(string title, long[] seen, int show)
    {
        var which = new List<int>();
        for (int block = 1; block < seen.Length; block++)
            if (blockShows[block] == show && seen[block] > 0) which.Add(block);
        if (which.Count == 0) return;
        which.Sort((a, b) => seen[b].CompareTo(seen[a]));
        var line = new StringBuilder("      ");
        for (int k = 0; k < which.Count && k < 12; k++)
            line.Append(k > 0 ? ", " : "").Append(blocks[which[k]]).Append(" (").Append(Count(seen[which[k]])).Append(")");
        if (which.Count > 12) line.Append(", and ").Append(which.Count - 12).Append(" more");
        Console.WriteLine(title);
        Console.WriteLine(line);
    }

    // ------------------------------------------------------------------ what can be seen

    static byte[] reach;                                // for every cell of the box: whether sight or light can get to it
    static byte[] boxCells;
    static readonly bool[] lets = new bool[256];        // which cells let sight or light through
    static readonly Queue<int> waiting = new Queue<int>();

    /// Finds every cell that sight or light can get to: from the open top of the box, and from the eye,
    /// through empty cells, small things, leaves and water, a cell at a time along the three axes (which
    /// is how Mundaiis' rays travel).
    static void Reach(byte[] cells, int eyeCell)
    {
        boxCells = cells;
        reach = new byte[cells.Length];
        lets[0] = true;
        for (int v = Blockland.Solid + Blockland.FirstSmall; v < 256; v++) lets[v] = true;
        lets[Blockland.Solid + Blockland.Leaves] = lets[Blockland.Solid + Blockland.PineLeaves] = lets[Blockland.Solid + Blockland.Water] = true;
        // straight down from the open top first: that is nearly all of it
        for (int c = 0; c < Slab; c++)
            for (int i = (SY - 1) * Slab + c; i >= 0 && lets[cells[i]]; i -= Slab) reach[i] = 1;
        // ...then sideways from there, and on: in under whatever overhangs
        for (int i = 0; i < reach.Length; i++)
            if (reach[i] != 0) Spread(i);
        Step(eyeCell);
        while (waiting.Count > 0) Spread(waiting.Dequeue());
    }

    static void Spread(int i)
    {
        int x = i % SX, z = i / SX % SZ, y = i / Slab;
        if (x > 0) Step(i - 1);
        if (x < SX - 1) Step(i + 1);
        if (z > 0) Step(i - SX);
        if (z < SZ - 1) Step(i + SX);
        if (y > 0) Step(i - Slab);
        if (y < SY - 1) Step(i + Slab);
    }

    static void Step(int i)
    {
        if (reach[i] != 0 || !lets[boxCells[i]]) return;
        reach[i] = 1;
        waiting.Enqueue(i);
    }

    /// Whether any of a cell's six faces is on a cell that sight can get to.
    static bool Faces(int i)
    {
        int x = i % SX, z = i / SX % SZ, y = i / Slab;
        return (x > 0 && reach[i - 1] != 0) || (x < SX - 1 && reach[i + 1] != 0) || (z > 0 && reach[i - SX] != 0)
            || (z < SZ - 1 && reach[i + SX] != 0) || (y > 0 && reach[i - Slab] != 0) || (y < SY - 1 && reach[i + Slab] != 0);
    }

    // ------------------------------------------------------------------ the file

    /// Writes the land's file (see Blockland.Read, which reads it): a few numbers about the land, then
    /// every cell of the box, a column at a time and each column from the bottom up, as runs of cells that
    /// hold the same (what they hold, then how many there are, less one); and after the cells, the shapes
    /// of the shaped blocks among them (see Blockland.ReadShapes): `shapes` says which shape each of those
    /// has. All of it is packed. It is written beside where it is to go, read back the way Mundaiis will
    /// read it and checked cell for cell, and only then takes the place of any file that was there.
    static long Write(string path, byte[] cells, Dictionary<int, int> shapes, double eyeX, double eyeY, double eyeZ, double tilt,
        int farLevel, double mist)
    {
        // The shaped cells, in the order the file has the cells in, and the shapes they use: numbered
        // anew, so that only those go into the file.
        var shaped = new List<int>();
        var used = new List<int>();
        var numbered = new Dictionary<int, int>();
        for (int c = 0; c < Slab; c++)
            for (int y = 0; y < SY; y++)
            {
                int i = y * Slab + c, shape;
                if (cells[i] < Blockland.Solid + Blockland.Slight) continue;
                if (!shapes.TryGetValue(i, out shape)) { cells[i] = 0; continue; }
                if (!numbered.ContainsKey(shape)) { numbered[shape] = used.Count; used.Add(shape); }
                shaped.Add(i);
            }
        var wrote = new Dictionary<int, int>();             // which shape (as numbered in the file) each shaped cell was given
        var tail = new MemoryStream();
        var after = new BinaryWriter(tail);
        after.Write(used.Count);
        foreach (int shape in used)
        {
            after.Write((byte)(Shapes.All[shape].Length / 7));
            after.Write(Shapes.All[shape]);
        }
        foreach (int i in shaped)
        {
            wrote[i] = numbered[shapes[i]];
            after.Write((ushort)wrote[i]);
        }
        after.Flush();

        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string draft = path + ".tmp";
        try
        {
            using (var file = new FileStream(draft, FileMode.Create, FileAccess.Write))
            {
                var head = new BinaryWriter(file);
                head.Write(Blockland.LayoutMark);
                head.Write((byte)Blockland.LayoutVersion);
                head.Write((ushort)SX);
                head.Write((ushort)SY);
                head.Write((ushort)SZ);
                head.Write((float)eyeX);
                head.Write((float)eyeY);
                head.Write((float)eyeZ);
                head.Write((float)tilt);
                head.Write((short)farLevel);                // past the far edge the ground carries on at this height...
                head.Write((byte)Blockland.Grass);          // ...made of this
                head.Write((float)mist);
                head.Write((float)(farLevel + 56.0));       // how high the far-off hills round the land stand
                head.Write(EdgeMist);
                // which way the sun comes up, seen from the eye: the world's east (see Blockland.Sunrise)
                head.Write((byte)(fx == 1 ? 1 : (rx == 1 ? 2 : (fx == -1 ? 3 : 4))));
                head.Flush();
                byte[] runs = new byte[Slab * 16];
                int n = 0;
                for (int c = 0; c < Slab; c++)
                    for (int y = 0; y < SY; )
                    {
                        byte holds = cells[y * Slab + c];
                        int count = 1;
                        while (y + count < SY && cells[(y + count) * Slab + c] == holds) count++;
                        if (n + 2 > runs.Length) Array.Resize(ref runs, runs.Length * 2);
                        runs[n++] = holds;
                        runs[n++] = (byte)(count - 1);
                        y += count;
                    }
                using (var packed = new DeflateStream(file, CompressionLevel.Optimal, true))
                {
                    packed.Write(runs, 0, n);
                    packed.Write(tail.GetBuffer(), 0, (int)tail.Length);
                }
            }
            using (var file = new FileStream(draft, FileMode.Open, FileAccess.Read))
            using (var land = new Blockland(file)) Check(land, cells, wrote);
            // (Mundaiis may be reading the old file at this very moment, to paint the desktop from it: its
            // place is free again a moment later)
            for (int tries = 0; ; tries++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(draft, path);
                    break;
                }
                catch (IOException) { if (tries >= 15) throw; }
                catch (UnauthorizedAccessException) { if (tries >= 15) throw; }
                System.Threading.Thread.Sleep(200);
            }
        }
        finally
        {
            if (File.Exists(draft)) File.Delete(draft);
        }
        return new FileInfo(path).Length;
    }

    /// The land as Mundaiis read it back must be the box, cell for cell, each shaped block with its own
    /// shape. (In the land, an empty cell holds how far away the nearest block is: always less than Solid.)
    static unsafe void Check(Blockland land, byte[] cells, Dictionary<int, int> shapes)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            int read = land.Cells[i], shape;
            if (cells[i] == 0 ? read >= Blockland.Solid : read != cells[i])
                throw new InvalidDataException("The land read back from its file is not the one that was written (at cell " + i + ").");
            if (shapes.TryGetValue(i, out shape) && land.ShapeAt(i) != shape)
                throw new InvalidDataException("The land read back from its file is not the one that was written (the shape at cell " + i + ").");
        }
    }
}
