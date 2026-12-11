using System;
using System.Collections.Generic;
using System.Drawing;

namespace GoldIsComing
{
    internal enum RainLevel { Light, Heavy, Fortune }
    internal enum GuardianPose { Idle, Wave, Panic }

    internal sealed class GoldPile
    {
        internal const int ColW = 4;
        private const float MaxHeight = 52;
        internal WindowSurface Surface;
        internal float[] Heights = new float[0];
        internal bool[] Occ = new bool[0];
        internal int Left, Right, Generation;
        internal float DragWind;
        internal double LastSpill = -10;

        internal int Top { get { return Surface.Bounds.Top; } }

        internal void Follow(WindowSurface surface, Rectangle desktop, int generation)
        {
            Surface = surface;
            Generation = generation;
            int inset = surface.Taskbar ? 3 : Math.Min(10, surface.Bounds.Width / 8);
            Left = Math.Max(desktop.Left, surface.Bounds.Left + inset);
            Right = Math.Max(Left, Math.Min(desktop.Right, surface.Bounds.Right - inset));
            int count = (Right - Left + ColW - 1) / ColW;
            if (Heights.Length != count)
            {
                float[] old = Heights;
                Heights = new float[count];
                Array.Copy(old, Heights, Math.Min(old.Length, count));
                Occ = new bool[count];
            }
            for (int i = 0; i < count; i++)
                Occ[i] = surface.IsCovered(Center(i), Top) ||
                    surface.IsCovered(Center(i), Top - 1);
        }

        internal float Center(int column)
        {
            return Math.Min(Right - .5f, Left + column * ColW + ColW * .5f);
        }

        internal int Column(float x)
        {
            return x >= Left && x < Right ? (int)((x - Left) / ColW) : -1;
        }

        internal bool Open(float x)
        {
            int col = Column(x);
            return col >= 0 && !Occ[col];
        }

        internal void Add(int col, float impulse, int radius)
        {
            for (int k = -radius; k <= radius; k++)
            {
                int i = col + k;
                if (i < 0 || i >= Heights.Length || Occ[i])
                    continue;
                float taper = Math.Min(1f, (Math.Min(i, Heights.Length - 1 - i) + 1) / 5f);
                float contribution = impulse * (1f - Math.Abs(k) / (float)(radius + 1));
                Heights[i] = Math.Min(MaxHeight * taper, Heights[i] + contribution);
            }
        }

        internal void Relax(float dt)
        {
            float speed = Math.Min(.46f, dt * 17f);
            for (int i = 1; i < Heights.Length; i++)
            {
                if (Occ[i - 1] || Occ[i])
                    continue;
                float slope = Heights[i - 1] - Heights[i];
                if (Math.Abs(slope) <= 2.65f)
                    continue;
                float transfer = (slope - Math.Sign(slope) * 2.65f) * speed;
                Heights[i - 1] -= transfer;
                Heights[i] += transfer;
            }
            for (int i = 0; i < Math.Min(5, Heights.Length); i++)
            {
                float cap = MaxHeight * (i + 1) / 5f;
                int other = Heights.Length - 1 - i;
                if (!Occ[i])
                    Heights[i] = Math.Min(cap, Heights[i]);
                if (!Occ[other])
                    Heights[other] = Math.Min(cap, Heights[other]);
            }
            DragWind *= Math.Max(0, 1f - dt * 4);
        }

        internal float Scoop(int middle, float speed)
        {
            float scooped = 0;
            for (int i = Math.Max(0, middle - 7); i <= Math.Min(Heights.Length - 1, middle + 7); i++)
            {
                if (Occ[i])
                    continue;
                float take = Math.Min(Heights[i], speed * (1 - Math.Abs(i - middle) / 8f));
                Heights[i] -= take;
                scooped += take;
            }
            return scooped;
        }
    }

    internal struct Drop
    {
        internal float X, Y, VX, VY, Phase, Spin;
        internal int Layer, Size;
        internal bool Coin, Clump;
        internal GoldPile Launch;
    }

    internal struct GoldSpark
    {
        internal float X, Y, VX, VY, Age, Life, Size;
        internal bool Star;
    }

    internal sealed class GoldBall
    {
        internal float X, Y, VX, VY, Radius, Roll, Age, TrailClock;
        internal bool Held;
        internal GoldPile Support;
    }

    internal sealed class Guardian
    {
        internal float X, Y, VX, VY, LocalX, Jiggle;
        internal double NextWave, WaveUntil, PanicUntil;
        internal GoldPile Support;
        internal GoldPile Launch;
        internal bool Airborne, Near;
    }

    internal sealed class PhysicsWorld
    {
        private const float Gravity = 690;
        private static readonly int[] RainRates = { 48, 114, 191 };
        private const int MaxDrops = 950;
        private const int MaxSparks = 370;
        private readonly Dictionary<IntPtr, GoldPile> byHandle = new Dictionary<IntPtr, GoldPile>();
        private readonly List<IntPtr> retired = new List<IntPtr>();
        private readonly Random random;
        private readonly AudioEngine audio;
        private int generation;
        private float rainCredit;
        private Point previousCursor;
        private bool cursorKnown;
        private GoldPile sweptPile;
        private float scoopMass;
        private double lastScoop;
        private GoldBall held;
        private float grabX, grabY, throwX, throwY;

        internal readonly List<GoldPile> Piles = new List<GoldPile>();
        internal readonly List<Drop> Drops = new List<Drop>(MaxDrops);
        internal readonly List<GoldSpark> Sparks = new List<GoldSpark>(MaxSparks);
        internal readonly List<GoldBall> Balls = new List<GoldBall>(16);
        internal readonly List<Guardian> Guardians = new List<Guardian>(8);
        internal DesktopSnapshot Desktop { get; private set; }
        internal RainLevel Level = RainLevel.Light;
        internal bool Caishen;
        internal bool Lanterns = true;
        internal double Time { get; private set; }
        internal double BurstUntil { get; private set; }
        internal GoldBall HeldBall { get { return held; } }

        internal PhysicsWorld(AudioEngine audio, bool deterministic)
        {
            this.audio = audio;
            random = deterministic ? new Random(121103) : new Random();
            Desktop = new DesktopSnapshot(NativeWin32.VirtualDesktop());
        }

        internal void Synchronize(DesktopSnapshot next, double scanSeconds)
        {
            Desktop = next;
            Piles.Clear();
            generation++;
            foreach (WindowSurface surface in next.Surfaces)
            {
                GoldPile pile;
                if (!byHandle.TryGetValue(surface.Handle, out pile))
                {
                    pile = new GoldPile();
                    byHandle.Add(surface.Handle, pile);
                }
                else if (pile.Surface.ProcessId != surface.ProcessId)
                {
                    Detach(pile, 0, 0);
                    pile = new GoldPile();
                    byHandle[surface.Handle] = pile;
                }
                else
                {
                    int dx = surface.Bounds.Left - pile.Surface.Bounds.Left;
                    int dy = surface.Bounds.Top - pile.Surface.Bounds.Top;
                    if (dx != 0 || dy != 0)
                        MovePile(pile, dx, dy, (float)Math.Max(.016, scanSeconds));
                }
                pile.Follow(surface, next.Bounds, generation);
                Piles.Add(pile);
            }
            retired.Clear();
            foreach (KeyValuePair<IntPtr, GoldPile> entry in byHandle)
            {
                GoldPile pile = entry.Value;
                if (pile.Generation == generation)
                    continue;
                if (Spill(pile, pile.DragWind * .5f, 6f, .68f))
                    audio.Play(SoundCue.Cascade);
                Detach(pile, pile.DragWind, 0);
                retired.Add(entry.Key);
            }
            foreach (IntPtr hwnd in retired)
                byHandle.Remove(hwnd);
        }

        private void MovePile(GoldPile pile, int dx, int dy, float elapsed)
        {
            float vx = Limit(dx / elapsed, -820, 820);
            float vy = Limit(dy / elapsed, -670, 670);
            int movement = Math.Abs(dx) + Math.Abs(dy);
            pile.DragWind = vx;
            if (movement >= 6 && Time - pile.LastSpill >= .11)
            {
                if (Spill(pile, vx, vy, movement >= 34 ? .78f : .36f))
                {
                    pile.LastSpill = Time;
                    audio.Play(SoundCue.Cascade);
                }
            }
            if (movement >= 33 || Math.Abs(vx) + Math.Abs(vy) >= 750)
            {
                Detach(pile, vx, vy);
                return;
            }
            foreach (Guardian guardian in Guardians)
            {
                if (guardian.Support == pile)
                {
                    guardian.PanicUntil = Time + .45;
                    guardian.Jiggle = Limit(vx * .009f, -4, 4);
                }
            }
        }

        private void Detach(GoldPile pile, float vx, float vy)
        {
            foreach (Guardian guardian in Guardians)
            {
                if (guardian.Support != pile)
                    continue;
                guardian.Support = null;
                guardian.Launch = pile;
                guardian.Airborne = true;
                guardian.VX = vx * .53f;
                guardian.VY = Limit(vy * .55f, -260, 100);
                guardian.PanicUntil = Time + .4;
            }
            foreach (GoldBall ball in Balls)
            {
                if (ball.Support == pile)
                {
                    ball.Support = null;
                    ball.VX += vx * .36f;
                    ball.VY = Limit(vy * .42f, -220, 120);
                }
            }
        }

        private bool Spill(GoldPile pile, float vx, float vy, float amount)
        {
            bool fell = false;
            int count = 0;
            int stride = Math.Max(4, pile.Heights.Length / 32);
            for (int start = 0; start < pile.Heights.Length && count < 36; start += stride)
            {
                float removed = 0;
                int source = -1;
                for (int col = start; col < Math.Min(start + stride, pile.Heights.Length); col++)
                {
                    if (pile.Occ[col] || pile.Heights[col] < 1f)
                        continue;
                    if (source < 0 || pile.Heights[col] > pile.Heights[source])
                        source = col;
                    float lift = pile.Heights[col] * amount;
                    pile.Heights[col] -= lift;
                    removed += lift;
                }
                if (source < 0 || removed < 2.7f || Drops.Count >= MaxDrops)
                    continue;
                Drop drop = new Drop();
                drop.X = pile.Center(source);
                drop.Y = pile.Top - Math.Max(1, pile.Heights[source]) - 1;
                drop.VX = vx * .61f + Range(-65, 65);
                drop.VY = Limit(vy * .58f, -255, 195) - Range(9, 50);
                drop.Phase = Range(0, 12);
                drop.Spin = Range(8, 15);
                drop.Layer = 2;
                drop.Coin = random.Next(5) == 0;
                drop.Size = (int)Limit(16 + removed * .16f, 16, 27);
                drop.Clump = true;
                drop.Launch = pile;
                Drops.Add(drop);
                count++;
                fell = true;
            }
            return fell;
        }

        internal void Step(float elapsed, Point cursor, bool useInput)
        {
            float dt = Limit(elapsed, 0, .05f);
            if (dt <= 0)
                return;
            Time += dt;
            float rain = RainRates[(int)Level];
            if (Time < BurstUntil)
                rain += 212 * (float)Math.Min(1, (BurstUntil - Time) * 2);
            rainCredit = Math.Min(24, rainCredit + dt * rain);
            while (rainCredit >= 1)
            {
                SpawnDrop();
                rainCredit--;
            }
            if (useInput)
                Sweep(cursor, dt);
            // Short substeps keep fast gold from tunneling through narrow ledges.
            int steps = Math.Max(1, (int)Math.Ceiling(dt / .0165f));
            float step = dt / steps;
            for (int i = 0; i < steps; i++)
            {
                foreach (GoldPile pile in Piles)
                    pile.Relax(step);
                UpdateDrops(step);
                UpdateBalls(step, cursor);
                UpdateGuardians(step, cursor, useInput);
                UpdateSparks(step);
            }
            previousCursor = cursor;
            cursorKnown = useInput;
        }

        private void SpawnDrop()
        {
            if (Drops.Count >= MaxDrops)
                return;
            Rectangle bounds = Desktop.Bounds;
            Drop drop = new Drop();
            int roll = random.Next(100);
            drop.Layer = roll < 33 ? 0 : roll < 71 ? 1 : 2;
            drop.Coin = drop.Layer != 2;
            drop.Size = drop.Layer == 0 ? 8 : drop.Layer == 1 ? random.Next(16, 23) : random.Next(20, 29);
            drop.X = Range(bounds.Left, bounds.Right);
            drop.Y = bounds.Top - Range(3, 38);
            drop.VX = Range(-20, 20);
            drop.VY = drop.Layer == 0 ? Range(82, 146) : Range(90, 204);
            drop.Phase = Range(0, 14);
            drop.Spin = Range(5, 12);
            Drops.Add(drop);
        }

        private void UpdateDrops(float dt)
        {
            Rectangle bounds = Desktop.Bounds;
            for (int i = Drops.Count - 1; i >= 0; i--)
            {
                Drop drop = Drops[i];
                float oldY = drop.Y;
                float breeze = (float)Math.Sin(Time * 1.45 + drop.Phase) * (drop.Layer == 0 ? 15 : 26);
                drop.X += (drop.VX + breeze) * dt;
                float acceleration = drop.Clump ? Gravity : drop.Layer == 0 ? 25 : drop.Layer == 1 ? 140 : 208;
                drop.VY = Math.Min(980, drop.VY + acceleration * dt);
                drop.Y += drop.VY * dt;
                float ledge;
                GoldPile landing = drop.Layer == 0 || drop.VY < 0 ? null :
                    FindLanding(drop.X, oldY, drop.Y, true, out ledge, drop.Launch);
                if (landing != null)
                {
                    int col = landing.Column(drop.X);
                    landing.Add(col, drop.Coin ? 1.65f : drop.Clump ? 3f : 2.5f, drop.Coin ? 2 : 3);
                    if (drop.Layer == 2 && random.Next(10) == 0)
                    {
                        audio.Play((SoundCue)random.Next(3));
                        AddSpark(drop.X, landing.Top - landing.Heights[col], Range(-32, 32),
                            -Range(15, 57), .3f, 1.5f, false);
                    }
                    RemoveDrop(i);
                }
                else if (drop.Y > bounds.Bottom + 48 || drop.X < bounds.Left - 200 || drop.X > bounds.Right + 200)
                    RemoveDrop(i);
                else
                    Drops[i] = drop;
            }
        }

        private void RemoveDrop(int i)
        {
            int last = Drops.Count - 1;
            Drops[i] = Drops[last];
            Drops.RemoveAt(last);
        }

        private GoldPile FindLanding(float x, float from, float to, bool useHeight, out float ledge, GoldPile ignore = null)
        {
            GoldPile selected = null;
            ledge = float.MaxValue;
            foreach (GoldPile pile in Piles)
            {
                if (pile == ignore)
                    continue;
                int col = pile.Column(x);
                if (col < 0 || pile.Occ[col])
                    continue;
                float y = pile.Top - (useHeight ? pile.Heights[col] : 0);
                if (y < from - 1.5f || y > to || y >= ledge || pile.Surface.IsCovered(x, y - 1))
                    continue;
                selected = pile;
                ledge = y;
            }
            return selected;
        }

        private void Sweep(Point cursor, float dt)
        {
            if (!cursorKnown || held != null)
                return;
            float delta = cursor.X - previousCursor.X;
            if (Math.Abs(delta) < 2 || Math.Abs(cursor.Y - previousCursor.Y) > 32)
                return;
            foreach (GoldPile pile in Piles)
            {
                int col = pile.Column(cursor.X);
                if (col < 0 || pile.Occ[col] || pile.Heights[col] < 2.4f ||
                    Math.Abs(cursor.Y - (pile.Top - pile.Heights[col])) > 13 ||
                    pile.Surface.IsCovered(cursor.X, cursor.Y))
                    continue;
                if (sweptPile != pile || Time - lastScoop > .35)
                    scoopMass = 0;
                sweptPile = pile;
                lastScoop = Time;
                scoopMass += pile.Scoop(col, Limit(Math.Abs(delta) * .22f, .8f, 3.8f));
                if (scoopMass >= 35)
                {
                    MakeOrGrowBall(pile, cursor.X, Limit(delta / Math.Max(.012f, dt), -420, 420) * .48f);
                    SparkBurst(cursor.X, pile.Top - 13, 6, false);
                    scoopMass -= 35;
                }
                return;
            }
        }

        private void MakeOrGrowBall(GoldPile pile, float x, float vx)
        {
            foreach (GoldBall ball in Balls)
            {
                if (ball.Support != pile || Math.Abs(x - ball.X) >= 34 || ball.Held)
                    continue;
                ball.Radius = Math.Min(31, ball.Radius + 2.4f);
                ball.VX = vx;
                ball.Y = pile.Top - ball.Radius;
                return;
            }
            if (Balls.Count >= 16)
                return;
            GoldBall created = new GoldBall();
            created.X = x;
            created.Radius = 16 + Math.Min(6, scoopMass / 15);
            created.Y = pile.Top - created.Radius;
            created.VX = vx;
            created.Support = pile;
            Balls.Add(created);
        }


        internal void Grab(GoldBall ball, Point cursor)
        {
            if (ball == null || held != null)
                return;
            held = ball;
            held.Held = true;
            held.Support = null;
            grabX = cursor.X - held.X;
            grabY = cursor.Y - held.Y;
            throwX = 0;
            throwY = 0;
        }

        internal void Release(Point cursor, bool toss)
        {
            if (held == null)
                return;
            held.X = cursor.X - grabX;
            held.Y = cursor.Y - grabY;
            held.VX = toss ? throwX * .54f : 0;
            held.VY = toss ? throwY * .32f : 0;
            held.Held = false;
            held = null;
        }

        private void UpdateBalls(float dt, Point cursor)
        {
            Rectangle screen = Desktop.Bounds;
            for (int i = Balls.Count - 1; i >= 0; i--)
            {
                GoldBall ball = Balls[i];
                ball.Age += dt;
                if (ball.Held)
                    FollowPointer(ball, cursor, dt);
                else
                {
                    ball.X += ball.VX * dt;
                    ball.Roll += ball.VX * dt * .07f;
                    if (ball.Support != null && ball.Support.Open(ball.X))
                    {
                        ball.Y = ball.Support.Top - ball.Radius;
                        ball.VX *= Math.Max(0, 1 - dt * 2.6f);
                    }
                    else
                    {
                        ball.Support = null;
                        float oldY = ball.Y + ball.Radius;
                        ball.VY = Math.Min(900, ball.VY + Gravity * dt);
                        ball.Y += ball.VY * dt;
                        float y;
                        GoldPile landing = ball.VY < 0 ? null :
                            FindLanding(ball.X, oldY, ball.Y + ball.Radius, false, out y);
                        if (landing != null)
                        {
                            ball.Support = landing;
                            ball.Y = landing.Top - ball.Radius;
                            ball.VY = 0;
                        }
                        else if (ball.Y + ball.Radius >= screen.Bottom + 1)
                        {
                            ball.Y = screen.Bottom - ball.Radius;
                            ball.VY = 0;
                            ball.VX *= Math.Max(0, 1 - dt * 3.4f);
                        }
                    }
                    if (ball.X < screen.Left - 80 || ball.X > screen.Right + 80 || ball.Age > 27)
                    {
                        Balls.RemoveAt(i);
                        continue;
                    }
                }

                ball.TrailClock -= dt;
                if (ball.TrailClock <= 0 && (ball.Held || Math.Abs(ball.VX) > 32 || Math.Abs(ball.VY) > 75))
                {
                    ball.TrailClock = .046f;
                    AddSpark(ball.X - Math.Sign(ball.VX) * ball.Radius * .62f, ball.Y + Range(-4, 10),
                        Range(-32, 32), -Range(8, 52), .41f, Range(1, 2.5f), false);
                }
            }

            for (int i = 0; i < Balls.Count; i++)
            for (int j = i + 1; j < Balls.Count; j++)
            {
                GoldBall first = Balls[i];
                GoldBall second = Balls[j];
                if (!CanMerge(first, second))
                    continue;
                float x = (first.X + second.X) * .5f;
                float y = (first.Y + second.Y) * .5f;
                GoldPile support = first.Support != null ? first.Support : second.Support;
                // A third ball joins the same merge when it is already touching the pair.
                for (int k = Balls.Count - 1; k > j; k--)
                {
                    if (CanMerge(first, Balls[k]))
                    {
                        if (held == Balls[k])
                            held = null;
                        Balls.RemoveAt(k);
                        break;
                    }
                }
                Balls.RemoveAt(j);
                Balls.RemoveAt(i);
                if (held == first || held == second)
                    held = null;
                SummonAt(x, y, support);
                return;
            }
        }

        private void FollowPointer(GoldBall ball, Point cursor, float dt)
        {
            float x = cursor.X - grabX;
            float y = cursor.Y - grabY;
            if (Math.Abs(x - ball.X) + Math.Abs(y - ball.Y) > .2f)
            {
                throwX = Limit((x - ball.X) / dt, -720, 720);
                throwY = Limit((y - ball.Y) / dt, -720, 720);
                ball.Roll += (x - ball.X) * .045f;
            }
            else
            {
                throwX *= Math.Max(0, 1 - dt * 14);
                throwY *= Math.Max(0, 1 - dt * 14);
            }
            ball.X = x;
            ball.Y = y;
        }

        private static bool CanMerge(GoldBall first, GoldBall second)
        {
            if (first.Age < .16f || second.Age < .16f)
                return false;
            float x = first.X - second.X;
            float y = first.Y - second.Y;
            float contact = (first.Radius + second.Radius) * .85f;
            return x * x + y * y <= contact * contact &&
                !Blocked(first.Support, second.X, second.Y) &&
                !Blocked(second.Support, first.X, first.Y);
        }

        private static bool Blocked(GoldPile pile, float x, float y)
        {
            return pile != null && pile.Surface.IsCovered(x, y);
        }

        internal void SummonAtCursor(Point cursor)
        {
            GoldPile support = null;
            float best = float.MaxValue;
            foreach (GoldPile pile in Piles)
            {
                if (!pile.Open(cursor.X))
                    continue;
                float distance = Math.Abs(cursor.Y - pile.Top);
                if (pile.Top < cursor.Y - 24)
                    distance += 340;
                if (distance < best)
                {
                    support = pile;
                    best = distance;
                }
            }
            if (support == null)
            {
                foreach (GoldPile pile in Piles)
                {
                    float middle = (pile.Left + pile.Right) * .5f;
                    if (!pile.Open(middle))
                        continue;
                    support = pile;
                    break;
                }
            }
            SummonAt(cursor.X, cursor.Y, support);
        }

        private void SummonAt(float x, float y, GoldPile support)
        {
            if (Guardians.Count >= 8)
                Guardians.RemoveAt(0);
            if (support == null)
            {
                float ledge;
                support = FindLanding(x, y - 18, Desktop.Bounds.Bottom, false, out ledge);
            }
            Guardian guardian = new Guardian();
            guardian.Support = support;
            if (support != null && support.Right - support.Left >= 40)
            {
                float margin = Math.Min(48, (support.Right - support.Left) * .27f);
                guardian.X = Limit(x, support.Left + margin, support.Right - margin);
                float openX;
                if (FindOpenPosition(support, guardian.X, out openX))
                    guardian.X = openX;
                guardian.Y = support.Top;
                guardian.LocalX = guardian.X - support.Surface.Bounds.Left;
            }
            else
            {
                guardian.Support = null;
                guardian.X = Limit(x, Desktop.Bounds.Left + 44, Desktop.Bounds.Right - 44);
                guardian.Y = Math.Max(Desktop.Bounds.Top + 90, y);
                guardian.Airborne = true;
            }
            guardian.NextWave = Time + 3.75;
            guardian.WaveUntil = Time + .78;
            Guardians.Add(guardian);
            SparkBurst(guardian.X, guardian.Y - 27, 34, true);
            audio.Play(SoundCue.Summon);
        }

        private static bool FindOpenPosition(GoldPile support, float near, out float x)
        {
            if (support.Open(near))
            {
                x = near;
                return true;
            }
            int best = -1;
            float distance = float.MaxValue;
            for (int i = 0; i < support.Occ.Length; i++)
            {
                float candidate = Math.Abs(near - support.Center(i));
                if (!support.Occ[i] && candidate < distance)
                {
                    best = i;
                    distance = candidate;
                }
            }
            x = best < 0 ? near : support.Center(best);
            return best >= 0;
        }

        private void UpdateGuardians(float dt, Point cursor, bool useInput)
        {
            foreach (Guardian guardian in Guardians)
            {
                if (guardian.Airborne)
                    Fall(guardian, dt);
                else if (guardian.Support != null)
                {
                    GoldPile pile = guardian.Support;
                    guardian.X = Limit(pile.Surface.Bounds.Left + guardian.LocalX, pile.Left + 2, pile.Right - 2);
                    guardian.Y = pile.Top;
                    guardian.Jiggle *= Math.Max(0, 1 - dt * 6);
                }

                bool near = useInput && Math.Abs(guardian.X - cursor.X) < 58 &&
                    cursor.Y > guardian.Y - 112 && cursor.Y < guardian.Y + 12 &&
                    !Blocked(guardian.Support, cursor.X, cursor.Y);
                if (!guardian.Airborne && Time >= guardian.PanicUntil &&
                    (Time >= guardian.NextWave || (near && !guardian.Near)))
                    Wave(guardian);
                guardian.Near = near;
            }
        }

        private void Fall(Guardian guardian, float dt)
        {
            float oldY = guardian.Y;
            guardian.X = Limit(guardian.X + guardian.VX * dt,
                Desktop.Bounds.Left + 38, Desktop.Bounds.Right - 38);
            guardian.VX *= Math.Max(0, 1 - dt * .48f);
            guardian.VY = Math.Min(920, guardian.VY + Gravity * dt);
            guardian.Y += guardian.VY * dt;
            float landingY;
            GoldPile landing = FindLanding(guardian.X, oldY,
                guardian.VY >= 0 ? guardian.Y : oldY - 3, false, out landingY, guardian.Launch);
            if (landing != null && guardian.VY >= 0)
            {
                guardian.Y = landingY;
                guardian.Support = landing;
                guardian.LocalX = guardian.X - landing.Surface.Bounds.Left;
                guardian.Airborne = false;
                guardian.Launch = null;
                guardian.PanicUntil = Time;
                SparkBurst(guardian.X, guardian.Y - 2, 7, false);
            }
            else if (guardian.Y >= Desktop.Bounds.Bottom)
            {
                guardian.Y = Desktop.Bounds.Bottom;
                guardian.Airborne = false;
                guardian.Launch = null;
                guardian.PanicUntil = Time;
            }
        }

        internal GuardianPose Pose(Guardian guardian)
        {
            if (guardian.Airborne || Time < guardian.PanicUntil)
                return GuardianPose.Panic;
            return Time < guardian.WaveUntil ? GuardianPose.Wave : GuardianPose.Idle;
        }

        internal void Wave(Guardian guardian)
        {
            if (guardian == null || guardian.Airborne || Time < guardian.PanicUntil)
                return;
            guardian.WaveUntil = Time + .85;
            guardian.NextWave = Time + Range(4.1f, 6.1f);
        }

        internal void Burst()
        {
            BurstUntil = Time + 3;
            audio.Play(SoundCue.Burst);
            Rectangle area = Desktop.Bounds;
            for (int i = 0; i < 42 && Drops.Count < MaxDrops; i++)
            {
                Drop drop = new Drop();
                drop.X = Range(area.Left + 6, area.Right - 6);
                drop.Y = area.Top + Range(4, area.Height * .24f);
                drop.Layer = i % 3;
                drop.Size = 16 + random.Next(13);
                drop.Coin = drop.Layer != 2;
                drop.Phase = Range(0, 8);
                drop.Spin = Range(7, 14);
                drop.VX = Range(-40, 40);
                drop.VY = Range(130, 320);
                Drops.Add(drop);
            }
        }

        private void SparkBurst(float x, float y, int count, bool stars)
        {
            for (int i = 0; i < count; i++)
            {
                double angle = random.NextDouble() * Math.PI * 2;
                float speed = Range(26, stars ? 215 : 100);
                AddSpark(x, y, (float)Math.Cos(angle) * speed,
                    (float)Math.Sin(angle) * speed - (stars ? 32 : 12),
                    Range(.26f, stars ? .81f : .55f), Range(1.4f, stars ? 5.8f : 3.4f),
                    stars && i % 3 == 0);
            }
        }

        private void AddSpark(float x, float y, float vx, float vy, float life, float size, bool star)
        {
            if (Sparks.Count >= MaxSparks)
                return;
            GoldSpark spark = new GoldSpark();
            spark.X = x; spark.Y = y;
            spark.VX = vx; spark.VY = vy;
            spark.Life = life; spark.Size = size; spark.Star = star;
            Sparks.Add(spark);
        }

        private void UpdateSparks(float dt)
        {
            for (int i = Sparks.Count - 1; i >= 0; i--)
            {
                GoldSpark spark = Sparks[i];
                spark.Age += dt;
                if (spark.Age >= spark.Life)
                {
                    int last = Sparks.Count - 1;
                    Sparks[i] = Sparks[last];
                    Sparks.RemoveAt(last);
                    continue;
                }
                spark.X += spark.VX * dt;
                spark.Y += spark.VY * dt;
                spark.VY += dt * 176;
                Sparks[i] = spark;
            }
        }

        internal void Clear()
        {
            foreach (GoldPile pile in Piles)
                Array.Clear(pile.Heights, 0, pile.Heights.Length);
            Drops.Clear();
            Balls.Clear();
            Guardians.Clear();
            Sparks.Clear();
            held = null;
            sweptPile = null;
            scoopMass = 0;
            BurstUntil = 0;
        }

        internal bool PlantSmokeFixture(IntPtr hwnd)
        {
            GoldPile pile;
            if (!byHandle.TryGetValue(hwnd, out pile) || pile.Heights.Length < 30)
                return false;
            int middle = pile.Heights.Length / 3;
            for (int i = 3; i < pile.Heights.Length - 3; i++)
            {
                if (pile.Occ[i])
                    continue;
                float mound = (float)Math.Sin(i * .12) * 6 + (float)Math.Sin(i * .041) * 5 + 11;
                pile.Heights[i] = Math.Max(3, mound);
            }
            SummonAt(pile.Center(middle), pile.Top, pile);
            return true;
        }

        private float Range(float min, float max) { return min + (float)random.NextDouble() * (max - min); }
        private static float Limit(float value, float lower, float upper) { return Math.Max(lower, Math.Min(upper, value)); }
    }
}

