using BitDo.Devices;

namespace BitDo.Manager;

internal enum Face { Ivory, Gray, Arrow, Red }

// Positions are in key units. IDs outside the byte range are visual controls only.
internal sealed record KeyCap(int Id, string Legend, double X, double Y,
    double Width = 1, double Height = 1, Face Face = Face.Ivory)
{
    internal bool Editable => Id is >= 0 and <= 255 && Keys108.IsKnown((byte)Id);
    internal bool External => Id is >= 234 and <= 241;
    internal string Name => Id <= 255 ? Keys108.Name((byte)Id) : Legend;
}

internal static class RetroLayout
{
    internal const int Fn = 256, Mute = 257, Calculator = 258, Lock = 259;
    internal static readonly IReadOnlyList<KeyCap> Board = Build();
    internal static readonly IReadOnlyList<KeyCap> External = Keys108.Buttons.Skip(2)
        .Select((id, i) => new KeyCap(id, Keys108.Name(id), i, 0, Face: Face.Red)).ToArray();

    private static KeyCap[] Build()
    {
        var result = new List<KeyCap>(108) { new(41, "Esc", 0, 0, Face: Face.Red) };
        for (int i = 0; i < 12; i++)
            result.Add(new(58 + i, $"F{i + 1}", 2 + i + i / 4 * .5, 0));

        void Row(int row, double start, params (byte Id, double Width)[] keys)
        {
            double x = start;
            foreach (var (id, width) in keys)
            {
                string legend = id switch
                {
                    44 => "", 53 => "\x60", 57 => "Caps", 224 or 228 => "Ctrl", 225 or 229 => "Shift",
                    226 or 230 => "Alt", 227 => "Win", 232 => "B", 233 => "A",
                    _ => Keys108.Name(id)
                };
                var face = id is 232 or 233 ? Face.Red :
                    width > 1 && id is not (44 or 49) ? Face.Gray : Face.Ivory;
                result.Add(new(id, legend, x, row, width, Face: face));
                x += width;
            }
        }
        Row(1, 0, (53,1), (30,1), (31,1), (32,1), (33,1), (34,1), (35,1), (36,1), (37,1),
            (38,1), (39,1), (45,1), (46,1), (42,2));
        Row(2, 0, (43,1.5), (20,1), (26,1), (8,1), (21,1), (23,1), (28,1), (24,1), (12,1),
            (18,1), (19,1), (47,1), (48,1), (49,1.5));
        Row(3, 0, (57,1.75), (4,1), (22,1), (7,1), (9,1), (10,1), (11,1), (13,1), (14,1),
            (15,1), (51,1), (52,1), (40,2.25));
        Row(4, 0, (225,2.25), (29,1), (27,1), (6,1), (25,1), (5,1), (17,1), (16,1),
            (54,1), (55,1), (56,1), (229,2.75));
        Row(5, 0, (224,1.25), (227,1.25), (226,1.25), (44,6.25), (230,1.25),
            (232,1.25), (233,1.25), (228,1.25));

        string[] nav = ["PrtSc", "ScrLk", "Pause", "Ins", "Home", "PgUp", "Del", "End", "PgDn"];
        for (int i = 0; i < nav.Length; i++)
            result.Add(new(70 + i, nav[i], 15.4 + i % 3, i / 3, Face: Face.Gray));
        result.Add(new(82, "↑", 16.4, 4, Face: Face.Arrow));
        result.Add(new(80, "←", 15.4, 5, Face: Face.Arrow));
        result.Add(new(81, "↓", 16.4, 5, Face: Face.Arrow));
        result.Add(new(79, "→", 17.4, 5, Face: Face.Arrow));

        void Pad(int row, params (int Id, string Legend)[] keys)
        {
            double x = 18.8;
            foreach (var (id, legend) in keys)
            {
                int width = id == 98 ? 2 : 1;
                result.Add(new(id, legend, x, row, width, id is 87 or 88 ? 2 : 1,
                    row < 2 || id is 87 or 88 ? Face.Gray : Face.Ivory));
                x += width;
            }
        }
        Pad(0, (Fn,"Fn"), (Mute,"Mute"), (Calculator,"Calc"), (Lock,"Lock"));
        Pad(1, (83,"Num"), (84,"/"), (85,"*"), (86,"−"));
        Pad(2, (95,"7"), (96,"8"), (97,"9"), (87,"+"));
        Pad(3, (92,"4"), (93,"5"), (94,"6"));
        Pad(4, (89,"1"), (90,"2"), (91,"3"), (88,"Enter"));
        Pad(5, (98,"0"), (99,"."));
        return result.ToArray();
    }
}
