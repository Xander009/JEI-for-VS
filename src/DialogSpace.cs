using System;

namespace JeiForVS
{
    public readonly record struct Box(double X, double Y, double W, double H)
    {
        public double Right => X + W;
        public bool Hits(Box o) => X < o.Right && o.X < Right && Y < o.Y + o.H && o.Y < Y + H;
    }

    public static class DialogSpace
    {
        public static double? FreeX(Box dlg, Box jei, double screenW, double gap, Func<Box, bool> taken)
        {
            bool jeiOnLeft = jei.X + jei.W / 2 < screenW / 2;
            double beside = jeiOnLeft ? jei.Right + gap : jei.X - gap - dlg.W;
            double? fallback = null;
            foreach (double x in new[] { beside, screenW - dlg.Right })
            {
                Box b = dlg with { X = x };
                if (x < 0 || b.Right > screenW || b.Hits(jei)) continue;
                if (!taken(b)) return x;
                fallback ??= x;
            }
            return fallback;
        }

        public static string SelfCheck()
        {
            var jei = new Box(1400, 100, 500, 800);
            var chest = new Box(1600, 300, 300, 200);
            var inventory = new Box(660, 200, 600, 600);
            double? a = FreeX(chest, jei, 1920, 10, _ => false);
            double? b = FreeX(chest, jei, 1920, 10, box => box.Hits(inventory));
            double? c = FreeX(chest, jei, 1920, 10, _ => true);
            double? d = FreeX(new Box(300, 300, 1500, 200), jei, 1920, 10, _ => false);
            double? e = FreeX(chest with { X = 20 }, new Box(10, 100, 500, 800), 1920, 10, _ => false);
            if (a != 1090) return "beside: " + a;
            if (b != 20) return "mirrored: " + b;
            if (c != 1090) return "fallback: " + c;
            if (d != null) return "too wide: " + d;
            if (e != 520) return "list on the left: " + e;
            return null;
        }
    }
}
