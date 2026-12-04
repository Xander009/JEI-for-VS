using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;

namespace JeiForVS
{
    /// <summary>Draws one recipe row (inputs, arrow, output, info line). Shared by the recipe view and the hover preview.</summary>
    public static class RecipeLayout
    {
        public const double S = GuiItemList.SlotStep;
        public const double ArrowX = 4 * S + 10;
        public const double OutX = 4 * S + 50;

        public static int SlotCount(RecipeEntry e) => e.Inputs.Length + 1;

        public static int Rows(RecipeEntry e)
        {
            int w = Math.Max(1, e.Width);
            return Math.Max(1, (e.Inputs.Length + w - 1) / w);
        }

        public static double Height(RecipeEntry e) => Rows(e) * S + InfoHeight(e) + PatternHeight(e) + 14;

        private const int PatternCols = 5;  // layers per row; 5 x 54 px fits both the recipe view and the hover preview
        private const double Cell = 3, LayerStep = 16 * Cell + 6;

        private static int Layers(RecipeEntry e) => e.Voxels?.GetLength(1) ?? 0;

        private static double PatternHeight(RecipeEntry e)
        {
            int n = Layers(e);
            return n == 0 ? 0 : 18 + (n + PatternCols - 1) / PatternCols * LayerStep;
        }

        /// <summary>Top-down view of every layer, bottom layer first, so the shape can be built without the in-world picker.</summary>
        private static double AddPattern(GuiComposer c, ElementBounds bg, RecipeEntry e, double y, double width)
        {
            bool[,,] v = e.Voxels;
            int sx = v.GetLength(0), layers = v.GetLength(1), sz = v.GetLength(2);
            int count = 0;
            foreach (bool b in v) if (b) count++;
            ElementBounds labelB = ElementBounds.Fixed(0, y, width, 16);
            ElementBounds drawB = ElementBounds.Fixed(0, y + 18, width, PatternHeight(e) - 18);
            bg.WithChildren(labelB, drawB);
            c.AddStaticText(L.F("Shape: {0} layers, {1} voxels (bottom layer first)", layers, count), CairoFont.WhiteDetailText(), labelB);
            c.AddStaticCustomDraw(drawB, (ctx, surface, b) =>
            {
                double cell = GuiElement.scaled(Cell), step = GuiElement.scaled(LayerStep);
                for (int l = 0; l < layers; l++)
                {
                    double ox = b.drawX + (l % PatternCols) * step, oy = b.drawY + (l / PatternCols) * step;
                    ctx.SetSourceRGBA(0, 0, 0, 0.35);
                    ctx.Rectangle(ox, oy, sx * cell, sz * cell);
                    ctx.Fill();
                    ctx.SetSourceRGBA(0.85, 0.75, 0.55, 1);
                    for (int x = 0; x < sx; x++)
                        for (int z = 0; z < sz; z++)
                            if (v[x, l, z]) ctx.Rectangle(ox + x * cell, oy + z * cell, cell, cell);
                    ctx.Fill();
                }
            });
            return y + PatternHeight(e);
        }

        // shortcut: estimates wrapped lines at ~55 characters (detail font, recipe view width); exact only with Cairo measuring.
        private static double InfoHeight(RecipeEntry e)
        {
            if (e.Info == null) return 0;
            int lines = 0;
            foreach (string para in e.Info.Split('\n')) lines += Math.Max(1, (para.Length + 54) / 55);
            return lines * 17 + 5;
        }

        /// <summary>
        /// Adds the row at <paramref name="y"/> and returns the y below it. Fills <paramref name="inv"/> from <paramref name="slot"/>,
        /// records wildcard cells in <paramref name="cycling"/>, and names the grids "in{key}" / "out{key}".
        /// </summary>
        public static double Add(GuiComposer c, ElementBounds bg, DummyInventory inv, ref int slot, RecipeEntry e, double y, double width,
            ItemIndex items, List<(int slot, ItemStack[] alts)> cycling, string key, out int[] inSlots)
        {
            int w = Math.Max(1, e.Width);
            int rows = Rows(e);

            inSlots = new int[e.Inputs.Length];
            for (int i = 0; i < e.Inputs.Length; i++)
            {
                inSlots[i] = slot;
                Ing ing = e.Inputs[i];
                if (ing != null)
                {
                    ItemStack[] alts = ing.Alts(items);
                    if (alts.Length > 0) inv[slot].Itemstack = alts[0];
                    if (alts.Length > 1) cycling?.Add((slot, alts));
                }
                slot++;
            }
            int outSlot = slot++;
            inv[outSlot].Itemstack = e.Output;

            ElementBounds inB = ElementStdBounds.SlotGrid(EnumDialogArea.None, 0, y, w, rows);
            ElementBounds arrowB = ElementBounds.Fixed(ArrowX, y + rows * S / 2 - 14, 36, 30);
            ElementBounds outB = ElementStdBounds.SlotGrid(EnumDialogArea.None, OutX, y + (rows - 1) * S / 2, 1, 1);
            bg.WithChildren(inB, arrowB, outB);
            c.AddItemSlotGrid(inv, null, w, inSlots, inB, "in" + key)
             .AddStaticText("->", CairoFont.WhiteMediumText(), arrowB)
             .AddItemSlotGrid(inv, null, 1, new[] { outSlot }, outB, "out" + key);

            y += rows * S + 4;
            if (e.Info != null)
            {
                double h = InfoHeight(e);
                ElementBounds infoB = ElementBounds.Fixed(0, y, width, h - 2);
                bg.WithChildren(infoB);
                c.AddStaticText(e.Info, CairoFont.WhiteDetailText(), infoB);
                y += h;
            }
            if (Layers(e) > 0) y = AddPattern(c, bg, e, y, width);
            return y + 10;
        }

        public static string Tint(AutoFill.Have h) => h switch
        {
            AutoFill.Have.No => "#a03030",
            AutoFill.Have.NearbyOnly => "#a08020",
            _ => null
        };

        public static bool CtrlHeld(ICoreClientAPI capi)
        {
            bool[] keys = capi.Input.KeyboardKeyStateRaw;
            return keys[(int)GlKeys.ControlLeft] || keys[(int)GlKeys.ControlRight];
        }

        public static bool ShiftHeld(ICoreClientAPI capi)
        {
            bool[] keys = capi.Input.KeyboardKeyStateRaw;
            return keys[(int)GlKeys.ShiftLeft] || keys[(int)GlKeys.ShiftRight];
        }
    }
}
