using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace GoldIsComing
{
    internal sealed class Renderer : IDisposable
    {
        private readonly AssetStore assets;
        private readonly NativeWin32.LayerBuffer[] buffers = new NativeWin32.LayerBuffer[2];
        private readonly List<GoldPile> lit = new List<GoldPile>(3);
        private readonly SolidBrush shadow = new SolidBrush(Color.FromArgb(69, 58, 38, 30));
        private readonly SolidBrush gold = new SolidBrush(Color.FromArgb(246, 255, 217, 124));
        private readonly SolidBrush darkGold = new SolidBrush(Color.FromArgb(226, 238, 160, 56));
        private readonly SolidBrush ballFill = new SolidBrush(Color.FromArgb(255, 255, 224, 130));
        private readonly SolidBrush glint = new SolidBrush(Color.White);
        private readonly SolidBrush dust = new SolidBrush(Color.FromArgb(170, 255, 222, 133));
        private readonly SolidBrush sparkPaint = new SolidBrush(Color.Gold);
        private readonly Pen ink = new Pen(Color.FromArgb(230, 58, 38, 30), 1.4f);
        private readonly Pen ballInk = new Pen(Color.FromArgb(246, 58, 38, 30), 1.8f);
        private readonly Pen wire = new Pen(Color.FromArgb(222, 244, 177, 76), 1.2f);
        private readonly Pen wireShade = new Pen(Color.FromArgb(154, 58, 38, 30), 2.6f);
        private readonly GraphicsPath path = new GraphicsPath();
        private readonly PointF[] diamond = new PointF[8];
        private readonly Bitmap lanternLight;
        private readonly Bitmap ballLight;
        private int next;
        private int presented = -1;
        private Rectangle desktop;

        internal Renderer(AssetStore assets)
        {
            this.assets = assets;
            lanternLight = Glow(Color.FromArgb(62, 255, 128, 42));
            ballLight = Glow(Color.FromArgb(83, 255, 188, 59));
            ink.LineJoin = LineJoin.Round;
            ballInk.LineJoin = LineJoin.Round;
        }

        private static Bitmap Glow(Color center)
        {
            Bitmap result = new Bitmap(96, 96, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(result))
            using (GraphicsPath ellipse = new GraphicsPath())
            {
                ellipse.AddEllipse(1, 1, 94, 94);
                using (PathGradientBrush brush = new PathGradientBrush(ellipse))
                {
                    brush.CenterColor = center;
                    brush.SurroundColors = new[] { Color.FromArgb(0, center) };
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillPath(brush, ellipse);
                }
            }
            return result;
        }

        internal void Draw(IntPtr window, PhysicsWorld world)
        {
            Rectangle target = world.Desktop.Bounds;
            if (buffers[0] == null || target != desktop)
                Resize(target);

            NativeWin32.LayerBuffer buffer = buffers[next];
            using (Graphics g = Graphics.FromImage(buffer.Bitmap))
            {
                g.Clear(Color.Transparent);
                g.TranslateTransform(-desktop.X, -desktop.Y);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.CompositingMode = CompositingMode.SourceOver;
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                foreach (Rectangle fullscreen in world.Desktop.Fullscreen)
                    g.ExcludeClip(fullscreen);
                DrawRain(g, world, 0);
                DrawRain(g, world, 1);

                ChooseLanterns(world);
                for (int i = world.Piles.Count - 1; i >= 0; i--)
                {
                    GoldPile pile = world.Piles[i];
                    Rectangle area = Rectangle.FromLTRB(pile.Left - 45, pile.Top - 125, pile.Right + 45, pile.Top + 94);
                    GraphicsState saved = g.Save();
                    ClipCover(g, pile.Surface, area);
                    DrawPile(g, pile);
                    if (lit.Contains(pile))
                        DrawLantern(g, pile, world.Time);
                    foreach (Guardian guardian in world.Guardians)
                        if (guardian.Support == pile)
                            DrawGuardian(g, world, guardian);
                    foreach (GoldBall ball in world.Balls)
                        if (ball.Support == pile)
                            DrawBall(g, ball);
                    g.Restore(saved);
                }

                DrawRain(g, world, 2);
                foreach (Guardian guardian in world.Guardians)
                    if (guardian.Support == null)
                        DrawGuardian(g, world, guardian);
                foreach (GoldBall ball in world.Balls)
                    if (ball.Support == null)
                        DrawBall(g, ball);
                DrawSparks(g, world.Sparks);
                g.Flush(FlushIntention.Sync);
            }
            buffer.Present(window, desktop);
            presented = next;
            next ^= 1;
        }

        private void Resize(Rectangle bounds)
        {
            NativeWin32.LayerBuffer first = new NativeWin32.LayerBuffer(bounds.Width, bounds.Height);
            NativeWin32.LayerBuffer second;
            try
            {
                second = new NativeWin32.LayerBuffer(bounds.Width, bounds.Height);
            }
            catch
            {
                first.Dispose();
                throw;
            }
            DisposeBuffers();
            buffers[0] = first;
            buffers[1] = second;
            desktop = bounds;
            next = 0;
            presented = -1;
        }

        private static void ClipCover(Graphics g, WindowSurface surface, Rectangle area)
        {
            foreach (Rectangle cover in surface.Cover)
                if (cover.IntersectsWith(area))
                    g.ExcludeClip(cover);
        }

        private void DrawRain(Graphics g, PhysicsWorld world, int layer)
        {
            foreach (Drop drop in world.Drops)
            {
                if (drop.Layer != layer)
                    continue;
                double phase = world.Time * drop.Spin + drop.Phase;
                if (layer == 0 && (int)(drop.Phase * 7) % 5 != 0)
                {
                    float size = 1.3f + (float)((1 + Math.Sin(phase)) * .55);
                    g.FillEllipse(dust, drop.X - size * .5f, drop.Y - size, size, size);
                    continue;
                }
                int view = (int)phase & 3;
                SpriteFrame frame = assets.Frame((drop.Coin ? AssetStore.Coin : AssetStore.Ingot) + view, drop.Size);
                g.DrawImageUnscaled(frame.Image, (int)Math.Round(drop.X - frame.Width * .5f),
                    (int)Math.Round(drop.Y) - frame.Height);
            }
        }

        private void DrawPile(Graphics g, GoldPile pile)
        {
            float[] height = pile.Heights;
            int i = 0;
            while (i < height.Length)
            {
                if (pile.Occ[i] || height[i] < .78f)
                {
                    i++;
                    continue;
                }
                int first = i;
                while (i < height.Length && !pile.Occ[i] && height[i] >= .78f)
                    i++;
                DrawMound(g, pile, first, i);
            }

            // Texture coordinates use a stable HWND/slot identity. A mound growing a pixel
            // changes how much gold is visible rather than changing every sprite in it.
            long hwnd = pile.Surface.Handle.ToInt64();
            for (int slot = 0; slot * 4 < height.Length; slot++)
            {
                uint seed = Hash(hwnd, slot);
                int col = Math.Min(height.Length - 1, slot * 4 + 1 + (int)(seed & 1));
                if (pile.Occ[col] || height[col] < 2.35f)
                    continue;
                DrawPileToken(g, pile, col, seed, false);
                if (height[col] >= 14 && (seed & 4) != 0)
                    DrawPileToken(g, pile, col, (seed >> 7) ^ 0x53B41A3u, true);
            }
        }

        private void DrawMound(Graphics g, GoldPile pile, int first, int end)
        {
            float startX = pile.Left + first * GoldPile.ColW;
            float endX = Math.Min(pile.Right, pile.Left + end * GoldPile.ColW);
            float ground = pile.Top;
            g.FillRectangle(shadow, startX, ground - 1, endX - startX, 2.3f);
            path.Reset();
            path.StartFigure();
            float prevX = startX;
            float prevY = ground;
            for (int k = first; k < end; k += 2)
            {
                float x = pile.Center(k);
                float y = ground - pile.Heights[k] * .82f;
                path.AddLine(prevX, prevY, x, y);
                prevX = x;
                prevY = y;
            }
            float lastX = pile.Center(end - 1);
            float lastY = ground - pile.Heights[end - 1] * .82f;
            path.AddLine(prevX, prevY, lastX, lastY);
            path.AddLine(lastX, lastY, endX, ground);
            path.CloseFigure();
            g.FillPath(gold, path);
            g.DrawPath(ink, path);
            if (end - first >= 3)
                g.FillRectangle(darkGold, startX + 3, ground - 2.4f, Math.Max(0, endX - startX - 6), 1.35f);
        }

        private void DrawPileToken(Graphics g, GoldPile pile, int col, uint seed, bool upper)
        {
            float h = pile.Heights[col];
            bool coin = (seed % 5) < 2;
            int id = (coin ? AssetStore.Coin : AssetStore.Ingot) + (int)((seed >> 3) & 3);
            int size = (coin ? 13 : 17) + (int)((seed >> 6) & 7);
            SpriteFrame frame = assets.Frame(id, size);
            float x = pile.Center(col);
            float baseY = pile.Top - (upper ? h * .85f : Math.Max(0, h * .28f - 1));
            if (x - frame.Width * .5f < pile.Left || x + frame.Width * .5f >= pile.Right)
                return;
            g.DrawImageUnscaled(frame.Image, (int)Math.Round(x - frame.Width * .5f),
                (int)Math.Round(baseY) - frame.Height);
        }

        private static uint Hash(long hwnd, int slot)
        {
            unchecked
            {
                uint value = (uint)hwnd ^ (uint)(hwnd >> 32) ^ ((uint)slot * 0x9E3779B9u);
                value ^= value >> 16;
                value *= 0x7FEB352Du;
                value ^= value >> 15;
                value *= 0x846CA68Bu;
                return value ^ (value >> 16);
            }
        }

        private void ChooseLanterns(PhysicsWorld world)
        {
            lit.Clear();
            if (!world.Lanterns)
                return;
            foreach (GoldPile pile in world.Piles)
            {
                if (pile.Surface.Taskbar || pile.Right - pile.Left < 204 || pile.Surface.Bounds.Height < 102)
                    continue;
                float x = LanternCenter(pile);
                if (pile.Open(x) && !pile.Surface.IsCovered(x, pile.Top + 27))
                    lit.Add(pile);
                if (lit.Count == 3)
                    break;
            }
        }

        private static float LanternCenter(GoldPile pile)
        {
            return pile.Left + (pile.Right - pile.Left) * .64f;
        }

        private void DrawLantern(Graphics g, GoldPile pile, double time)
        {
            double phase = (Hash(pile.Surface.Handle.ToInt64(), 11) & 255) / 37.0;
            float center = LanternCenter(pile);
            float width = Math.Min(128, (pile.Right - pile.Left) * .31f);
            float top = pile.Top + 1;
            float sag = 16f + (float)Math.Sin(time * 2.1 + phase) * 2.1f;
            float weightX = center + (float)Math.Sin(time * 2.2 + phase) * 3.9f +
                Math.Max(-12, Math.Min(12, pile.DragWind * .035f));
            float start = center - width * .5f;
            float end = center + width * .5f;
            // Center of a suspended chain droops under the lantern, with motion coupled to the ledge.
            g.DrawBezier(wireShade, start, top, weightX - width * .34f, top + sag * 1.33f,
                weightX + width * .34f, top + sag * 1.33f, end, top);
            g.DrawBezier(wire, start, top, weightX - width * .34f, top + sag * 1.33f,
                weightX + width * .34f, top + sag * 1.33f, end, top);
            float x = center * .25f + weightX * .75f;
            int y = (int)Math.Round(top + sag);
            SpriteFrame frame = assets.Frame(AssetStore.Lantern, 32);
            float halo = 58f + (float)Math.Sin(time * 2.9 + phase) * 5f;
            g.DrawImage(lanternLight, x - halo * .5f, y + 17 - halo * .5f, halo, halo);
            g.DrawImageUnscaled(frame.Image, (int)Math.Round(x - frame.Width * .5f), y);
        }

        private void DrawGuardian(Graphics g, PhysicsWorld world, Guardian guardian)
        {
            SpriteFrame frame;
            RectangleF box = GuardianBox(world, guardian, out frame);
            if (!guardian.Airborne)
                g.FillEllipse(shadow, guardian.X - box.Width * .32f, guardian.Y - 2.7f, box.Width * .64f, 3.7f);
            g.DrawImage(frame.Image, box);
        }

        private RectangleF GuardianBox(PhysicsWorld world, Guardian guardian, out SpriteFrame frame)
        {
            GuardianPose pose = world.Pose(guardian);
            int id = (world.Caishen ? AssetStore.Caishen : AssetStore.Cat) + (int)pose;
            frame = assets.Frame(id, 104);
            float breath = pose == GuardianPose.Idle ? (float)Math.Sin(world.Time * 3.35 + guardian.X * .008f) : 0;
            float height = frame.Height + breath * 2.3f;
            float scale = 1 - breath * .010f;
            float wiggle = pose == GuardianPose.Panic && !guardian.Airborne
                ? guardian.Jiggle * (float)Math.Sin(world.Time * 34) : 0;
            return new RectangleF(guardian.X + wiggle - frame.PivotX * scale, guardian.Y - height,
                frame.Width * scale, height);
        }

        private void DrawBall(Graphics g, GoldBall ball)
        {
            float r = ball.Radius;
            float d = r * 2;
            g.DrawImage(ballLight, ball.X - r - 12, ball.Y - r - 12, d + 24, d + 24);
            g.FillEllipse(ballFill, ball.X - r, ball.Y - r, d, d);
            g.DrawEllipse(ballInk, ball.X - r, ball.Y - r, d, d);
            int view = (int)Math.Abs(ball.Roll) & 3;
            SpriteFrame face = assets.Frame(AssetStore.Ingot + view, (int)(d * .80f));
            g.DrawImageUnscaled(face.Image, (int)Math.Round(ball.X - face.Width * .5f),
                (int)Math.Round(ball.Y - face.Height * .45f));
            g.FillEllipse(glint, ball.X - r * .56f, ball.Y - r * .57f, 4.1f, 3.3f);
        }

        private void DrawSparks(Graphics g, List<GoldSpark> sparks)
        {
            foreach (GoldSpark spark in sparks)
            {
                float remain = 1 - spark.Age / spark.Life;
                float size = Math.Max(.6f, spark.Size * remain);
                sparkPaint.Color = Color.FromArgb((int)(remain * 251), 255, spark.Star ? 226 : 193, 109);
                if (spark.Star)
                {
                    const float inner = .29f;
                    float x = spark.X, y = spark.Y, d = size * inner;
                    diamond[0] = new PointF(x, y - size);
                    diamond[1] = new PointF(x + d, y - d);
                    diamond[2] = new PointF(x + size, y);
                    diamond[3] = new PointF(x + d, y + d);
                    diamond[4] = new PointF(x, y + size);
                    diamond[5] = new PointF(x - d, y + d);
                    diamond[6] = new PointF(x - size, y);
                    diamond[7] = new PointF(x - d, y - d);
                    g.FillPolygon(sparkPaint, diamond);
                }
                else
                    g.FillEllipse(sparkPaint, spark.X - size / 2, spark.Y - size / 2, size, size);
            }
        }

        internal bool Hit(PhysicsWorld world, Point cursor, out GoldBall ball, out Guardian guardian)
        {
            ball = null;
            guardian = null;
            foreach (Rectangle fullscreen in world.Desktop.Fullscreen)
                if (fullscreen.Contains(cursor))
                    return false;

            for (int i = world.Balls.Count - 1; i >= 0; i--)
            {
                GoldBall candidate = world.Balls[i];
                float dx = cursor.X - candidate.X, dy = cursor.Y - candidate.Y;
                if (dx * dx + dy * dy <= candidate.Radius * candidate.Radius &&
                    (candidate.Support == null || !candidate.Support.Surface.IsCovered(cursor.X, cursor.Y)))
                {
                    ball = candidate;
                    return true;
                }
            }

            for (int i = world.Guardians.Count - 1; i >= 0; i--)
            {
                Guardian candidate = world.Guardians[i];
                SpriteFrame frame;
                RectangleF bounds = GuardianBox(world, candidate, out frame);
                if (frame.Hits(bounds, cursor) &&
                    (candidate.Support == null || !candidate.Support.Surface.IsCovered(cursor.X, cursor.Y)))
                {
                    guardian = candidate;
                    return true;
                }
            }
            return false;
        }

        internal void SavePng(string destination)
        {
            if (presented < 0)
                throw new InvalidOperationException("No composited frame has been presented.");
            buffers[presented].Bitmap.Save(destination, ImageFormat.Png);
        }

        private void DisposeBuffers()
        {
            for (int i = 0; i < buffers.Length; i++)
            {
                if (buffers[i] == null)
                    continue;
                buffers[i].Dispose();
                buffers[i] = null;
            }
        }

        public void Dispose()
        {
            DisposeBuffers();
            path.Dispose();
            lanternLight.Dispose();
            ballLight.Dispose();
            shadow.Dispose();
            gold.Dispose();
            darkGold.Dispose();
            ballFill.Dispose();
            glint.Dispose();
            dust.Dispose();
            sparkPaint.Dispose();
            ink.Dispose();
            ballInk.Dispose();
            wire.Dispose();
            wireShade.Dispose();
        }
    }
}

