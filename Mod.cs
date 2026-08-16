using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.Graphics.Capture;
using TerrariaModder.Core;
using TerrariaModder.Core.Events;
using TerrariaModder.Core.Logging;

namespace OptimizedCursor
{
    /// <summary>
    /// Replaces Terraria's software-drawn cursor with an OS hardware cursor built
    /// from the game's own cursor art. The compositor moves a hardware cursor at
    /// the monitor's refresh rate, so the cursor stays smooth even at low game FPS.
    ///
    /// Falls back to the vanilla software cursor whenever hardware rendering can't
    /// reproduce it: gamepad cursor, rainbow cursor, and the camera/capture menu.
    /// </summary>
    public class Mod : IMod
    {
        public string Id => "optimized-cursor";
        public string Name => "Optimized Cursor";
        public string Version => "1.0.0";

        private ILogger _log;
        private OptimizedCursorConfig _config;
        private Harmony _harmony;
        private bool _hooked;

        // --- per-frame state shared with the Harmony prefixes ---
        private static volatile bool _skipVanilla;

        private enum Mode { Vanilla, Hardware, Hidden }

        // --- SDL cursor lifetime ---
        private static IntPtr _sdlCursor = IntPtr.Zero;
        private static IntPtr _sdlSurface = IntPtr.Zero;
        private static GCHandle _pixelHandle;

        // key of the currently-built cursor image; rebuild when it changes
        private struct CursorKey : IEquatable<CursorKey>
        {
            public int TextureIndex;
            public bool Thick;
            public float Scale;
            public Color Tint;
            public Color Border;

            public bool Equals(CursorKey o) =>
                TextureIndex == o.TextureIndex && Thick == o.Thick && Scale == o.Scale
                && Tint == o.Tint && Border == o.Border;
        }

        private CursorKey _builtKey;
        private bool _built;
        private bool _loggedFrameError;
        private Mode _lastMode = (Mode)(-1);
        private int _diagCounter;
        private int _modeLogsLeft = 10;
        private bool _loggedRebuildFail;

        private readonly Dictionary<int, (Color[] px, int w, int h)> _texCache
            = new Dictionary<int, (Color[], int, int)>();

        public void Initialize(ModContext context)
        {
            _log = context.Logger;
            _config = context.GetConfig<OptimizedCursorConfig>() ?? new OptimizedCursorConfig();

            if (Environment.GetEnvironmentVariable("TERRARIA_MODDER_DEDSERV") == "1")
            {
                _log.Info("OptimizedCursor: dedicated server — skipping");
                return;
            }

            _harmony = new Harmony("com.nevenit.optimizedcursor");
            _harmony.Patch(
                AccessTools.Method(typeof(Main), nameof(Main.DrawCursor)),
                prefix: new HarmonyMethod(typeof(Mod), nameof(DrawCursor_Prefix)));
            _harmony.Patch(
                AccessTools.Method(typeof(Main), nameof(Main.DrawThickCursor)),
                prefix: new HarmonyMethod(typeof(Mod), nameof(DrawThickCursor_Prefix)));

            // OnUIOverlay fires from the core's own DrawCursor prefix every frame,
            // menus included — OnPostUpdate is gated behind !Main.gameMenu and never
            // fires on the title screen.
            FrameEvents.OnUIOverlay += OnFrame;
            _hooked = true;
            _log.Info("OptimizedCursor initialized — hardware cursor active when eligible");
        }

        public void Unload()
        {
            if (!_hooked)
                return;
            FrameEvents.OnUIOverlay -= OnFrame;
            _harmony?.UnpatchAll(_harmony.Id);
            _skipVanilla = false;
            SDL3.SDL.SDL_HideCursor();
            DestroySdlCursor();
            _hooked = false;
        }

        // --- Harmony prefixes: skip vanilla cursor drawing while the HW cursor runs ---

        // Priority.Last: a false-returning prefix also skips all later-running
        // prefixes on the same method — and the core's own DrawCursor prefix
        // (which fires OnUIOverlay and draws mod UI panels) must run first.
        [HarmonyPriority(Priority.Last)]
        private static bool DrawCursor_Prefix() => !_skipVanilla;

        [HarmonyPriority(Priority.Last)]
        private static bool DrawThickCursor_Prefix(ref Vector2 __result)
        {
            if (_skipVanilla)
            {
                // vanilla returns the offset the main cursor should shift by;
                // our composite bakes that in, so report none
                __result = Vector2.Zero;
                return false;
            }
            return true;
        }

        // --- per-frame state machine (main thread, after game update) ---

        private void OnFrame()
        {
            try
            {
                var mode = ComputeMode();

                if (mode == Mode.Hardware)
                {
                    var key = CurrentKey();
                    if (!_built || !key.Equals(_builtKey))
                    {
                        if (RebuildCursor(key))
                        {
                            _builtKey = key;
                            _built = true;
                        }
                        else
                        {
                            mode = Mode.Vanilla; // textures not ready yet — retry next frame
                        }
                    }
                }

                if (++_diagCounter >= 120)
                {
                    _diagCounter = 0;
                    SDL3.SDL.SDL_GetMouseState(out float sx, out float sy);
                    var pp = Main.instance.GraphicsDevice.PresentationParameters;
                    SDL3.SDL.SDL_GetWindowSize(Main.instance.Window.Handle, out int ww, out int wh);
                    var flags = SDL3.SDL.SDL_GetWindowFlags(Main.instance.Window.Handle);
                    _log.Debug($"OptimizedCursor diag: mode={mode} game=({Main.mouseX},{Main.mouseY}) sdl=({sx:F0},{sy:F0}) win=({ww}x{wh}) bb=({pp.BackBufferWidth}x{pp.BackBufferHeight}) flags={flags}");
                }

                if (mode != _lastMode && _modeLogsLeft > 0)
                {
                    _modeLogsLeft--;
                    _log.Info($"OptimizedCursor: mode -> {mode} (menu={Main.gameMenu})");
                    _lastMode = mode;
                }

                _skipVanilla = mode != Mode.Vanilla;

                // Unconditional per-frame re-assert keeps us authoritative even if
                // something else (FNA's IsMouseVisible, focus loss on alt-tab from
                // fullscreen) reset SDL's cursor or its visibility.
                if (mode == Mode.Hardware)
                {
                    if (_sdlCursor != IntPtr.Zero && !SDL3.SDL.SDL_SetCursor(_sdlCursor))
                        LogShowFailOnce("SDL_SetCursor");
                    if (!SDL3.SDL.SDL_ShowCursor())
                        LogShowFailOnce("SDL_ShowCursor");
                }
                else
                {
                    SDL3.SDL.SDL_HideCursor();
                }
            }
            catch (Exception ex)
            {
                _skipVanilla = false;
                SDL3.SDL.SDL_HideCursor();
                if (!_loggedFrameError)
                {
                    _loggedFrameError = true;
                    _log.Error($"OptimizedCursor: disabled after error: {ex}");
                }
            }
        }

        private Mode ComputeMode()
        {
            if (!_config.Enabled)
                return Mode.Vanilla;

            // vanilla hides the cursor while dragging the menu sun/moon
            if (Main.gameMenu && Main.alreadyGrabbingSunOrMoon)
                return Mode.Hidden;

            // gamepad cursor has its own crosshair rendering — let vanilla handle it
            if (PlayerInput.SettingsForUI.ShowGamepadCursor)
                return Mode.Vanilla;

            // rainbow cursor cycles hue every frame — not worth a rebuild-per-frame
            if (!Main.gameMenu && Main.LocalPlayer != null && Main.LocalPlayer.hasRainbowCursor)
                return Mode.Vanilla;

            // camera mode draws its own oversized cursor
            if (CaptureManager.Instance != null && CaptureManager.Instance.Active)
                return Mode.Vanilla;

            // When the backbuffer doesn't match the window (fullscreen at a
            // non-native resolution), the game rescales mouse coordinates and a
            // hardware cursor can never line up with where clicks land.
            var game = Main.instance;
            if (game?.Window != null && game.GraphicsDevice != null)
            {
                SDL3.SDL.SDL_GetWindowSize(game.Window.Handle, out int ww, out int wh);
                var pp = game.GraphicsDevice.PresentationParameters;
                if (ww != pp.BackBufferWidth || wh != pp.BackBufferHeight)
                    return Mode.Vanilla;
            }

            return Mode.Hardware;
        }

        private CursorKey CurrentKey()
        {
            bool smart = Main.SmartCursorIsUsed;
            // Vanilla draws the cursor inside the UI-scale transform, and cursorScale
            // itself pulse-animates every frame. Bake UIScale in; track the live pulse
            // only when the user opts into per-frame rebuilds.
            float scale = Main.UIScale * (_config.AnimateColorPulse ? Main.cursorScale : 1f);
            return new CursorKey
            {
                TextureIndex = smart ? 1 : 0,
                Thick = Main.ThickMouse,
                Scale = (float)Math.Round(scale, 2),
                Tint = _config.AnimateColorPulse ? Main.cursorColor : Main.mouseColor,
                Border = Main.MouseBorderColor,
            };
        }

        // --- cursor image construction ---

        private bool GetTexturePixels(int index, out Color[] px, out int w, out int h)
        {
            if (_texCache.TryGetValue(index, out var cached))
            {
                (px, w, h) = cached;
                return true;
            }
            px = null; w = 0; h = 0;
            var asset = TextureAssets.Cursors[index];
            var tex = asset?.Value;
            if (tex == null || tex.Width <= 1)
                return false;
            w = tex.Width;
            h = tex.Height;
            px = new Color[w * h];
            tex.GetData(px);
            _texCache[index] = (px, w, h);
            return true;
        }

        /// <summary>
        /// Rasterizes the vanilla cursor draw sequence into one RGBA bitmap:
        ///   thick border (Cursors[11+smart], MouseBorderColor, x1.1, 4 unit offsets +(2,2))
        ///   shadow      (Cursors[smart], tint*(0.2,0.2,0.2,0.5), x1.1, +(1,1))
        ///   main        (Cursors[smart], tint, x1.0)
        /// and hands it to SDL as a color cursor with hotspot (0,0).
        /// </summary>
        private bool RebuildCursor(CursorKey key)
        {
            if (!GetTexturePixels(key.TextureIndex, out var basePx, out int bw, out int bh))
                return false;

            (Color[] px, int w, int h) border = default;
            if (key.Thick && !GetTexturePixels(11 + key.TextureIndex, out border.px, out border.w, out border.h))
                return false;

            float s = Math.Max(0.1f, key.Scale);
            var layers = new List<(Color[] px, int w, int h, float scale, float ox, float oy, Color tint)>();
            float bonus = 0f;
            if (key.Thick)
            {
                bonus = 2f;
                foreach (var (dx, dy) in new[] { (0f, 1f), (1f, 0f), (0f, -1f), (-1f, 0f) })
                    layers.Add((border.px, border.w, border.h, 1.1f * s, dx + 2f, dy + 2f, key.Border));
            }
            var shadow = new Color(
                (int)(key.Tint.R * 0.2f), (int)(key.Tint.G * 0.2f),
                (int)(key.Tint.B * 0.2f), (int)(key.Tint.A * 0.5f));
            layers.Add((basePx, bw, bh, 1.1f * s, bonus + 1f, bonus + 1f, shadow));
            layers.Add((basePx, bw, bh, s, bonus, bonus, key.Tint));

            int cw = 0, ch = 0;
            foreach (var l in layers)
            {
                cw = Math.Max(cw, (int)Math.Ceiling(l.ox + l.w * l.scale));
                ch = Math.Max(ch, (int)Math.Ceiling(l.oy + l.h * l.scale));
            }
            cw = Math.Min(Math.Max(cw, 1), 128);
            ch = Math.Min(Math.Max(ch, 1), 128);

            var canvas = new byte[cw * ch * 4]; // RGBA, straight alpha
            foreach (var l in layers)
            {
                int outW = (int)(l.w * l.scale), outH = (int)(l.h * l.scale);
                for (int dy = 0; dy < outH; dy++)
                {
                    int cy = (int)l.oy + dy;
                    if (cy < 0 || cy >= ch) continue;
                    int sy = Math.Min((int)(dy / l.scale), l.h - 1);
                    for (int dx = 0; dx < outW; dx++)
                    {
                        int cx = (int)l.ox + dx;
                        if (cx < 0 || cx >= cw) continue;
                        int sx = Math.Min((int)(dx / l.scale), l.w - 1);
                        var c = l.px[sy * l.w + sx];
                        if (c.A == 0) continue;
                        int sr = c.R * l.tint.R / 255, sg = c.G * l.tint.G / 255,
                            sb = c.B * l.tint.B / 255, sa = c.A * l.tint.A / 255;
                        if (sa == 0) continue;
                        int o = (cy * cw + cx) * 4;
                        int da = canvas[o + 3];
                        int outA = sa + da * (255 - sa) / 255;
                        if (outA == 0) continue;
                        canvas[o + 0] = (byte)((sr * sa + canvas[o + 0] * da * (255 - sa) / 255) / outA);
                        canvas[o + 1] = (byte)((sg * sa + canvas[o + 1] * da * (255 - sa) / 255) / outA);
                        canvas[o + 2] = (byte)((sb * sa + canvas[o + 2] * da * (255 - sa) / 255) / outA);
                        canvas[o + 3] = (byte)outA;
                    }
                }
            }

            var handle = GCHandle.Alloc(canvas, GCHandleType.Pinned);
            var surface = SDL3.SDL.SDL_CreateSurfaceFrom(
                cw, ch, SDL3.SDL.SDL_PixelFormat.SDL_PIXELFORMAT_ABGR8888,
                handle.AddrOfPinnedObject(), cw * 4);
            if (surface == IntPtr.Zero)
            {
                handle.Free();
                LogRebuildFailOnce("SDL_CreateSurfaceFrom");
                return false;
            }
            var cursor = SDL3.SDL.SDL_CreateColorCursor(surface, 0, 0);
            if (cursor == IntPtr.Zero)
            {
                SDL3.SDL.SDL_DestroySurface(surface);
                handle.Free();
                LogRebuildFailOnce("SDL_CreateColorCursor");
                return false;
            }

            SDL3.SDL.SDL_SetCursor(cursor);
            DestroySdlCursor();
            _sdlCursor = cursor;
            _sdlSurface = surface;
            _pixelHandle = handle;
            return true;
        }

        private bool _loggedShowFail;

        private void LogShowFailOnce(string stage)
        {
            if (_loggedShowFail) return;
            _loggedShowFail = true;
            _log.Warn($"OptimizedCursor: {stage} failed: {SDL3.SDL.SDL_GetError()}");
        }

        private void LogRebuildFailOnce(string stage)
        {
            if (_loggedRebuildFail) return;
            _loggedRebuildFail = true;
            _log.Warn($"OptimizedCursor: {stage} failed: {SDL3.SDL.SDL_GetError()}");
        }

        private static void DestroySdlCursor()
        {
            if (_sdlCursor != IntPtr.Zero)
            {
                SDL3.SDL.SDL_DestroyCursor(_sdlCursor);
                _sdlCursor = IntPtr.Zero;
            }
            if (_sdlSurface != IntPtr.Zero)
            {
                SDL3.SDL.SDL_DestroySurface(_sdlSurface);
                _sdlSurface = IntPtr.Zero;
            }
            if (_pixelHandle.IsAllocated)
                _pixelHandle.Free();
        }
    }
}
