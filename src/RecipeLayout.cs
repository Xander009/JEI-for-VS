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

        public static double Height(RecipeEntry e) => Rows(e) * S + (e.Info != null ? 22 : 0) + 14;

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
                ElementBounds infoB = ElementBounds.Fixed(0, y, width, 20);
                bg.WithChildren(infoB);
                c.AddStaticText(e.Info, CairoFont.WhiteDetailText(), infoB);
                y += 22;
            }
            return y + 10;
        }

        public static string Tint(AutoFill.Have h) => h switch
        {
            AutoFill.Have.No => "#a03030",
            AutoFill.Have.NearbyOnly => "#a08020",
            _ => null
        };

        public static bool ShiftHeld(ICoreClientAPI capi)
        {
            bool[] keys = capi.Input.KeyboardKeyStateRaw;
            return keys[(int)GlKeys.ShiftLeft] || keys[(int)GlKeys.ShiftRight];
        }
    }
}
