using System;
using System.Collections.Generic;
using System.Linq;

namespace DexManager.Services
{
    internal static class ScrcpyScreenShortcut
    {
        private static readonly int[] Keys = { 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C };
        private static readonly string[] Names = { "lctrl", "rctrl", "lalt", "ralt", "lsuper", "rsuper" };
        internal static int[] Parse(string additional)
        {
            var tokens = ScrcpyService.TokenizeArguments(additional).ToArray();
            var value = "lalt,lsuper,rsuper";
            for (int i = 0; i < tokens.Length; i++)
            {
                var parts = tokens[i].Split(new[] { '=' }, 2);
                if (parts[0].Length < 3 || !"--shortcut-mod".StartsWith(parts[0], StringComparison.Ordinal)) continue;
                if (parts.Length == 2) value = parts[1];
                else if (i + 1 < tokens.Length) value = tokens[++i];
            }
            var result = new List<int>();
            foreach (var combination in value.Split(','))
            {
                int mask = 0; bool valid = true;
                foreach (var part in combination.Split('+'))
                {
                    int index = Array.IndexOf(Names, part);
                    if (index < 0) { valid = false; break; }
                    mask |= 1 << index;
                }
                if (valid && mask != 0) result.Add(mask);
            }
            return result.ToArray();
        }
        internal static int[] PreferredKeys(int[] alternatives)
        {
            if (alternatives == null || alternatives.Length == 0) return new int[0];
            return Keys.Where((key, index) => (alternatives[0] & (1 << index)) != 0).ToArray();
        }
        internal static bool Matches(int[] alternatives, Func<int, bool> down)
        {
            int current = 0;
            for (int i = 0; i < Keys.Length; i++) if (down(Keys[i])) current |= 1 << i;
            return alternatives != null && alternatives.Contains(current);
        }
    }
}
