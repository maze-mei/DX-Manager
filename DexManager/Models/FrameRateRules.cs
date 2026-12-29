using System;

namespace DexManager.Models
{
    public static class FrameRateRules
    {
        public const int ExperimentalMaxFps = 120;
        public static bool IsSupported(int fps) { return fps == 30 || fps == 60 || fps == ExperimentalMaxFps; }
        // Legacy API name: detects a 120 FPS timing request. Actual screen-off routing depends
        // on whether Native DeX is active; simulated displays retain normal scrcpy power control.
        public static bool RequiresScreenOn(int fps) { return fps >= ExperimentalMaxFps; }
        public static bool AllowsScreenOffOption(int fps, bool nativeCurtain)
        { return !RequiresScreenOn(fps) || nativeCurtain; }

        public static void ApplyScreenOffPolicy(int fps, bool nativeCurtain, ref bool screenOff, ref bool? previous)
        {
            if (!AllowsScreenOffOption(fps, nativeCurtain))
            {
                previous = previous ?? screenOff;
                screenOff = false;
            }
            else
            {
                screenOff = previous ?? screenOff;
                previous = null;
            }
        }

        public static void Normalize(int fps, ref bool screenOff, ref bool? previous)
        {
            // Migrate the old forced-screen-on backup once. At 120 FPS the same preference now
            // requests a phone-wide screen curtain; it is no longer discarded by normalization.
            screenOff = previous ?? screenOff;
            previous = null;
        }

        public static void RequireConsent(int fps, bool confirmed)
        {
            if (RequiresScreenOn(fps) && !confirmed)
                throw new InvalidOperationException("120 FPS requires confirmation before start.");
        }

        public static void Normalize(ScrcpySettings settings)
        { Normalize(settings, true); }

        public static void Normalize(ScrcpySettings settings, bool nativeCurtain)
        {
            if (!IsSupported(settings.MaxFps)) settings.MaxFps = 60;
            var off = settings.TurnScreenOff;
            var previous = settings.TurnScreenOffBeforeHighFps;
            ApplyScreenOffPolicy(settings.MaxFps, nativeCurtain, ref off, ref previous);
            settings.TurnScreenOff = off;
            settings.TurnScreenOffBeforeHighFps = previous;
        }

        public static void Normalize(SingleWindowSlotSettings settings)
        { Normalize(settings, true); }

        public static void Normalize(SingleWindowSlotSettings settings, bool nativeCurtain)
        {
            if (!IsSupported(settings.MaxFps)) settings.MaxFps = 60;
            var off = settings.TurnScreenOff;
            var previous = settings.TurnScreenOffBeforeHighFps;
            ApplyScreenOffPolicy(settings.MaxFps, nativeCurtain, ref off, ref previous);
            settings.TurnScreenOff = off;
            settings.TurnScreenOffBeforeHighFps = previous;
        }

        public static void Normalize(SingleWindowAppProfile settings)
        {
            if (!IsSupported(settings.MaxFps)) settings.MaxFps = 60;
            var off = settings.TurnScreenOff;
            var previous = settings.TurnScreenOffBeforeHighFps;
            Normalize(settings.MaxFps, ref off, ref previous);
            settings.TurnScreenOff = off;
            settings.TurnScreenOffBeforeHighFps = previous;
        }
    }
}
