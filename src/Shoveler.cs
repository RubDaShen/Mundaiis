using System;

namespace Mundaiis
{
    internal struct V2
    {
        public float X, Y;
        public V2(float x, float y) { X = x; Y = y; }
        public static V2 operator +(V2 a, V2 b) { return new V2(a.X + b.X, a.Y + b.Y); }
        public static V2 operator -(V2 a, V2 b) { return new V2(a.X - b.X, a.Y - b.Y); }
        public static V2 operator *(V2 a, float k) { return new V2(a.X * k, a.Y * k); }
        public float Length { get { return (float)Math.Sqrt(X * X + Y * Y); } }
        public static float Dot(V2 a, V2 b) { return a.X * b.X + a.Y * b.Y; }

        /// A vector of the given length at the given angle (degrees: 0 = forward, 90 = up).
        public static V2 Polar(float degrees, float length)
        {
            double r = degrees * Math.PI / 180.0;
            return new V2((float)Math.Cos(r) * length, (float)Math.Sin(r) * length);
        }

        /// The angle of this vector, in degrees (-180..180).
        public float Angle { get { return (float)(Math.Atan2(Y, X) * 180.0 / Math.PI); } }
    }

    /// One stick figure as the overlay draws it this frame, in screen pixels.
    internal sealed class StickFigure
    {
        public const int MaxLines = 16;
        public readonly V2[] A = new V2[MaxLines], B = new V2[MaxLines];
        public int Lines;
        public V2 Head;
        public float HeadRadius, Stroke;
        public float Opacity = 1f;                 // below 1 while it fades in or out
        public float Left, Top, Right, Bottom;     // rough bounds, to skip other displays
        public float BladeFront;                   // screen x of the blade's leading edge
        public V2 BladeCenter;
        public readonly V2[] Snow = new V2[3];     // snow heaped on the blade
        public readonly float[] SnowR = new float[3];
        public int SnowCount;
    }

    /// A shovelful thrown over the shoulder: it arcs away into the distance and vanishes.
    internal sealed class Tossed
    {
        public float X, Y, VX, VY, R, Age, Life, Scale;
    }

    /// A blue stick figure that clears the snow off a taskbar, or off the bottom of a screen.
    ///
    /// It arrives and leaves with a little "ta-da": arms flung up and out, legs apart, the shovel
    /// held up in one hand. It fades in like that, swells a touch and folds down into its working
    /// pose; to leave, it unfolds from whatever it was doing, swells, settles and fades away.
    ///
    /// In between, every shovelful has six beats:
    ///   1. the arms swing back to take impulse,
    ///   2. the shovel swings down, under and drives into the snow,
    ///   3. it walks, pushing snow onto the blade,
    ///   4. a slow, heavy lift that sags a little under the weight and steadies,
    ///   5. a quick throw over the shoulder that slowly comes to rest,
    ///   6. the arms come down calmly, ready for the next one.
    ///
    /// The shovel goes round like a wheel: forward along the ground, up at the front, back over the
    /// top, down behind, then swung forward under the figure again. The arms follow the way a person
    /// really handles a shovel: the hands slide along the shaft (choked up for the low swing, back at
    /// the handle for the push), and each arm bends only the way a real elbow can.
    internal sealed class Shoveler
    {
        // Proportions, as fractions of the figure's height. Local space: x forward, y up,
        // origin on the ground between the feet.
        const float Torso = 0.30f, ShoulderAt = 0.27f, HeadR = 0.224f;
        const float Thigh = 0.25f, Shin = 0.25f, UpperArm = 0.20f, Forearm = 0.20f;
        const float Handle = 0.56f, Blade = 0.17f, BladeBack = 0.08f, BladeTilt = 35f, GripBar = 0.06f;
        const float StrokeWidth = 0.075f;   // line thickness
        const float WalkCycle = 0.7f;       // ground covered by one full walk cycle (two steps)
        const float PushSteps = 6f;         // steps taken while pushing each shovelful (whole numbers)
        const float StepTime = 0.3f;        // seconds per step while pushing
        const float PushDistance = WalkCycle * PushSteps * 0.5f;   // ground covered by a usual shovelful
        const float ScoopHeight = 0.30f;    // the swinging blade picks snow up once its edge is this low...
        const float ScoopSpeed = 8f;        // ...and no faster than this (figure heights per second)

        // Arriving and leaving: the ta-da pose and its timing.
        const float StarHip = 0.41f, StarFoot = 0.28f;                // hips a little lower, feet wide apart
        const float StarRearAngle = -210f, StarRearDist = 0.396f;     // one arm up and back (it swings down and behind to get there)
        const float StarFrontAngle = 30f, StarFrontDist = 0.3995f;    // the other up and forward
        const float StarPhi = 96f, StarGrip = 0.21f;                  // the shovel upright, its shaft passing through the raised hand
        const float Hop = 0.05f;                                      // the feet leave the ground a little on the way
        const float EdgeInset = 0.75f;                                // how far in from the end of the floor it appears
        const float PopScale = 1.15f;                                 // how much it swells
        const float FadeTime = 1.0f;                                  // seconds to fade in, and to fade out
        const float SwellTime = 0.22f, UnfoldTime = 0.42f;            // arriving: swell, then fold down to work
        const float ExtendTime = 0.36f, SettleTime = 0.26f;           // leaving: fling out and swell, then settle

        /// A pose. The body: where the hips are and how far the torso leans (degrees, forward).
        /// The rear hand (the one nearer the handle's end): an angle and distance from the shoulder,
        /// so it travels in arcs. The shovel: its angle (degrees), how far down the handle the rear
        /// hand grips it (Grip) and how far apart the hands are (Spread).
        internal struct Key
        {
            public float HipX, Hip, Lean, HandAngle, HandDist, Phi, Grip, Spread;

            /// Builds a pose from where the rear hand should be, in the figure's own coordinates.
            public static Key Pose(float hipX, float hip, float lean, float handX, float handY,
                                   float phi, float grip, float spread)
            {
                V2 d = new V2(handX, handY) - ShoulderOf(hipX, hip, lean);
                Key k;
                k.HipX = hipX; k.Hip = hip; k.Lean = lean;
                k.HandAngle = d.Angle;
                k.HandDist = d.Length;
                k.Phi = phi; k.Grip = grip; k.Spread = spread;
                return k;
            }

            public static Key Lerp(Key a, Key b, float t)
            {
                Key k;
                k.HipX = MathX.Lerp(a.HipX, b.HipX, t);
                k.Hip = MathX.Lerp(a.Hip, b.Hip, t);
                k.Lean = MathX.Lerp(a.Lean, b.Lean, t);
                k.HandAngle = MathX.Lerp(a.HandAngle, b.HandAngle, t);
                k.HandDist = MathX.Lerp(a.HandDist, b.HandDist, t);
                k.Phi = MathX.Lerp(a.Phi, b.Phi, t);
                k.Grip = MathX.Lerp(a.Grip, b.Grip, t);
                k.Spread = MathX.Lerp(a.Spread, b.Spread, t);
                return k;
            }

            /// The same pose with the shovel turned a further number of degrees.
            public Key Turned(float degrees)
            {
                Key k = this;
                k.Phi += degrees;
                return k;
            }
        }

        /// Everything about the figure at one moment: the body, both hands (each as an angle and a
        /// distance from the shoulder), the shovel and the feet. Blending two of these never twists a
        /// limb: each hand swings round the shoulder, the feet stay under the hips, and the elbows and
        /// knees are worked out afterwards, bending the one way they can.
        struct Stance
        {
            public float HipX, Hip, Lean, RearAngle, RearDist, FrontAngle, FrontDist, Phi, Grip;
            public V2 FootA, FootB;

            public static Stance Lerp(Stance a, Stance b, float t)
            {
                Stance s;
                s.HipX = MathX.Lerp(a.HipX, b.HipX, t);
                s.Hip = MathX.Lerp(a.Hip, b.Hip, t);
                s.Lean = MathX.Lerp(a.Lean, b.Lean, t);
                s.RearAngle = MathX.Lerp(a.RearAngle, b.RearAngle, t);
                s.RearDist = MathX.Lerp(a.RearDist, b.RearDist, t);
                s.FrontAngle = MathX.Lerp(a.FrontAngle, b.FrontAngle, t);
                s.FrontDist = MathX.Lerp(a.FrontDist, b.FrontDist, t);
                s.Phi = MathX.Lerp(a.Phi, b.Phi, t);
                s.Grip = MathX.Lerp(a.Grip, b.Grip, t);
                s.FootA = a.FootA + (b.FootA - a.FootA) * t;
                s.FootB = a.FootB + (b.FootB - a.FootB) * t;
                return s;
            }
        }

        /// How a move speeds up and slows down.
        internal enum Ease { Linear, Smooth, Sine, In, Out, OutStrong }

        internal struct Step
        {
            public Key From, To;
            public float Seconds;
            public Ease Ease;

            public Step(Key from, Key to, float seconds, Ease ease)
            {
                From = from; To = to; Seconds = seconds; Ease = ease;
            }
        }

        //                                     hips        lean   rear hand      shovel  grip   spread
        static readonly Key Rest   = Key.Pose( 0.00f, 0.455f,  5f,  0.070f, 0.360f, 205f, 0.24f,  0.10f);  // arms lowered, shovel trailing
        static readonly Key Windup = Key.Pose(-0.03f, 0.45f,  15f, -0.164f, 0.421f, 155f, 0.24f,  0.10f);  // arms swung back, taking impulse
        static readonly Key Drag   = Key.Pose(-0.015f, 0.44f,  6f,  0.080f, 0.360f, 215f, 0.30f,  0.10f);  // arms coming through, blade trailing low
        static readonly Key Swing  = Key.Pose( 0.00f, 0.43f,   4f,  0.300f, 0.500f, 285f, 0.17f,  0.10f);  // blade whipped through, skimming
        static readonly Key Dig    = Key.Pose( 0.03f, 0.42f,  26f,  0.220f, 0.325f, 325f, 0.02f,  0.16f);  // blade in the snow
        static readonly Key Raised = Key.Pose( 0.00f, 0.46f,   3f,  0.160f, 0.440f, 384f, 0.02f,  0.24f);  // heavy shovelful lifted
        static readonly Key Sag    = Key.Pose( 0.00f, 0.43f,   8f,  0.170f, 0.410f, 368f, 0.02f,  0.22f);  // sags under the weight
        static readonly Key Steady = Key.Pose( 0.00f, 0.455f,  4f,  0.160f, 0.435f, 376f, 0.02f,  0.22f);  // steadies before the throw
        static readonly Key Heave  = Key.Pose( 0.00f, 0.475f,  0f,  0.260f, 0.460f, 438f, 0.02f,  0.22f);  // one hand down, one up: it flies
        static readonly Key Thrown = Key.Pose(-0.02f, 0.465f, -6f,  0.100f, 0.440f, 545f, 0.10f,  0.10f);  // swung right over, pointing back

        /// One shovelful, beat by beat. The last step ends where the first begins.
        internal static readonly Step[] Steps =
        {
            new Step(Rest,   Windup, 0.30f, Ease.Sine),          // 1. arms go back to take impulse
            new Step(Windup, Drag,   0.14f, Ease.In),            // 2. the arms swing down, the blade trailing...
            new Step(Drag,   Swing,  0.10f, Ease.Linear),        //    ...it whips through under...
            new Step(Swing,  Dig,    0.14f, Ease.Linear),        //    ...and drives into the snow
            new Step(Dig,    Dig,    PushSteps * StepTime, Ease.Linear), // 3. walk, pushing snow onto the blade
            new Step(Dig,    Raised, 0.34f, Ease.Out),           // 4. slow, heavy lift...
            new Step(Raised, Sag,    0.13f, Ease.Smooth),        //    ...sags a little...
            new Step(Sag,    Steady, 0.13f, Ease.Smooth),        //    ...and steadies
            new Step(Steady, Heave,  0.15f, Ease.In),            // 5. a quick heave: the snow flies off...
            new Step(Heave,  Thrown, 0.50f, Ease.OutStrong),     //    ...the shovel swings over and slowly comes to rest
            new Step(Thrown, Rest.Turned(360f), 0.42f, Ease.Smooth), // 6. calmly lower the arms
        };
        internal const int PushStep = 4, ThrowStep = 8;
        const float ReleaseAt = 0.75f;     // how far through the heave the snow leaves the blade
        internal static readonly float[] StepStart = new float[Steps.Length + 1];
        internal static readonly float CycleTime;

        static Shoveler()
        {
            for (int i = 0; i < Steps.Length; i++) StepStart[i + 1] = StepStart[i] + Steps[i].Seconds;
            CycleTime = StepStart[Steps.Length];
        }

        /// What it is doing: arriving (fade in, swell, fold down), working, or leaving
        /// (fling out, settle, fade away).
        enum Stage { FadeIn, Swell, Unfold, Work, Extend, Settle, FadeOut }

        public readonly Surface S;
        public readonly int Dir;                   // +1 works towards the right, -1 towards the left
        public readonly float Size, Scale;         // Size = figure height in pixels
        public readonly StickFigure Figure = new StickFigure();
        public bool Done;

        readonly Random rnd;
        Stage stage = Stage.FadeIn;
        float stageTime;
        Stance from, star, last;                   // a blend runs from..star; last = the stance just drawn
        float pop = 1f, popFrom = 1f;              // the figure's scale right now, and where a swell began
        float x, time, walk, walkBase, carried;
        float cycleFrom, cycleLength, stride = 1f; // this shovelful: where it began, how far it goes, step length
        bool tossed;
        int frontier;                              // next column of snow to clear
        V2 tipAt, bladeAt;                         // the blade's edge (figure units) and middle (pixels from the floor)

        public Shoveler(Surface s, int dir, Random rnd)
        {
            S = s;
            Dir = dir;
            Scale = s.Scale;
            Size = 44f * s.Scale;
            this.rnd = rnd;
            float inset = EdgeInset * Size;        // just inside the end it starts from
            x = dir > 0 ? s.Left + inset : s.Right - inset;
            frontier = dir > 0 ? 0 : s.W - 1;
            Pose(Rest, false);                     // the pose it will fold down into...
            from = last;
            star = StarFor(ref from);              // ...and the one it arrives in
            Figure.Opacity = 0f;
            Show(1f, 1f);
        }

        float R01() { return (float)rnd.NextDouble(); }

        public void Update(float dt, World w)
        {
            if (Done) return;
            if (stage < Stage.Extend && (S.Dead || S.Idle || !w.Settings.Shoveler)) Leave(w);
            stageTime += dt;
            float s, e;
            switch (stage)
            {
                case Stage.FadeIn:
                    s = MathX.Clamp01(stageTime / FadeTime);
                    Figure.Opacity = s;
                    Show(1f, 1f);
                    if (s >= 1f) Enter(Stage.Swell);
                    break;
                case Stage.Swell:
                    s = MathX.Clamp01(stageTime / SwellTime);
                    Show(1f, MathX.Lerp(1f, PopScale, Apply(Ease.Sine, s)));
                    if (s >= 1f) Enter(Stage.Unfold);
                    break;
                case Stage.Unfold:
                    s = MathX.Clamp01(stageTime / UnfoldTime);
                    e = Apply(Ease.Smooth, s);
                    Show(1f - e, MathX.Lerp(PopScale, 1f, e));
                    if (s >= 1f)
                    {
                        Enter(Stage.Work);
                        PlanShovelful();
                    }
                    break;
                case Stage.Work:
                    Work(dt, w);
                    break;
                case Stage.Extend:
                    s = MathX.Clamp01(stageTime / ExtendTime);
                    Show(Apply(Ease.Smooth, s), MathX.Lerp(popFrom, PopScale, Apply(Ease.Out, s)));
                    if (s >= 1f) Enter(Stage.Settle);
                    break;
                case Stage.Settle:
                    s = MathX.Clamp01(stageTime / SettleTime);
                    Show(1f, MathX.Lerp(PopScale, 1f, Apply(Ease.Smooth, s)));
                    if (s >= 1f) Enter(Stage.FadeOut);
                    break;
                default:
                    s = MathX.Clamp01(stageTime / FadeTime);
                    Figure.Opacity = 1f - s;
                    Show(1f, 1f);
                    if (s >= 1f) Done = true;
                    break;
            }
        }

        void Enter(Stage next)
        {
            stage = next;
            stageTime = 0f;
        }

        /// One frame of shovelling.
        void Work(float dt, World w)
        {
            V2 bladeBefore = bladeAt;
            time += dt;
            int step;
            float eased;
            Key pose = PoseAt(time, out step, out eased);
            float push = step < PushStep ? 0f : (step > PushStep ? 1f : eased);
            x = cycleFrom + Dir * cycleLength * push;
            walk = walkBase + PushSteps * 0.5f * push;     // the legs carry on from the last shovelful
            pop = 1f;
            Pose(pose, step == PushStep);
            Clear(step, dt);
            if (!tossed && (step > ThrowStep || (step == ThrowStep && eased >= ReleaseAt)))
            {
                tossed = true;
                Toss(w, (bladeAt - bladeBefore) * (1f / Math.Max(dt, 0.001f)));
            }
            if (time >= CycleTime)
            {
                time = Math.Min(time - CycleTime, 0.2f);
                walkBase += PushSteps * 0.5f;
                walk = walkBase;
                tossed = false;
                if (!PlanShovelful()) Leave(w);            // the far end is clear: time to go
            }
        }

        /// Shares the snow still ahead out into equal shovelfuls, so that the last one ends with the
        /// blade exactly at the far end. False when there is nothing left to do.
        bool PlanShovelful()
        {
            float reach = BladeFrontX() * Size - 2f;
            float end = Dir > 0 ? S.Right - reach : S.Left + reach;
            float ahead = Dir * (end - x);
            float usual = PushDistance * Size;
            cycleFrom = x;
            if (ahead < 1f)
            {
                cycleLength = 0f;
                return false;
            }
            cycleLength = ahead / Math.Max(1, (int)Math.Round(ahead / usual));
            stride = MathX.Clamp(cycleLength / usual, 0.35f, 1.6f);
            return true;
        }

        /// Stops whatever it is doing and says goodbye, straight from the pose it is in.
        void Leave(World w)
        {
            if (!S.Dead) S.Barrier = -1;
            if (carried > 0f) Toss(w, new V2());           // whatever was on the blade goes flying
            if (stage == Stage.FadeIn)
            {
                stage = Stage.FadeOut;                     // barely here yet: just fade away again
                stageTime = (1f - Figure.Opacity) * FadeTime;
                return;
            }
            from = last;
            star = StarFor(ref from);
            popFrom = pop;
            Enter(Stage.Extend);
        }

        /// The ta-da pose to blend to from stance a. The rear arm gets there by swinging down and
        /// back, the front arm forward and up, and the shovel turns whichever way is shorter.
        static Stance StarFor(ref Stance a)
        {
            if (a.RearAngle > 90f) a.RearAngle -= 360f;    // already up and back: carry on the same way round
            Stance s;
            s.HipX = 0f; s.Hip = StarHip; s.Lean = 0f;
            s.RearAngle = StarRearAngle; s.RearDist = StarRearDist;
            s.FrontAngle = StarFrontAngle; s.FrontDist = StarFrontDist;
            s.Phi = StarPhi + 360f * (float)Math.Round((a.Phi - StarPhi) / 360f);
            s.Grip = StarGrip;
            bool aLeads = a.FootA.X >= a.FootB.X;          // each foot goes out on its own side
            s.FootA = new V2(aLeads ? StarFoot : -StarFoot, 0f);
            s.FootB = new V2(aLeads ? -StarFoot : StarFoot, 0f);
            return s;
        }

        /// Draws the figure part of the way (u: 0 = working pose, 1 = ta-da) at the given scale.
        void Show(float u, float scale)
        {
            pop = scale;
            Stance st = Stance.Lerp(from, star, u);
            float lift = Hop * (float)Math.Sin(Math.PI * u);
            st.FootA.Y += lift;
            st.FootB.Y += lift;
            Draw(st, -1f);
        }

        /// The pose at a moment of the shovelful, which step that is, and how far through it (eased).
        internal static Key PoseAt(float time, out int step, out float eased)
        {
            int k = 0;
            while (k < Steps.Length - 1 && time >= StepStart[k + 1]) k++;
            float s = MathX.Clamp01((time - StepStart[k]) / Steps[k].Seconds);
            float e = Apply(Steps[k].Ease, s);
            step = k;
            eased = e;
            return Key.Lerp(Steps[k].From, Steps[k].To, e);
        }

        static float Apply(Ease ease, float s)
        {
            switch (ease)
            {
                case Ease.Smooth: return s * s * (3f - 2f * s);
                case Ease.Sine: return 0.5f - 0.5f * (float)Math.Cos(Math.PI * s);
                case Ease.In: return s * s;                                       // speeds up into the snow
                case Ease.Out: return 1f - (1f - s) * (1f - s);                   // slows to a stop
                case Ease.OutStrong: { float u = 1f - s; return 1f - u * u * u * u; }   // fast, then a long fade
                default: return s;
            }
        }

        /// Scrapes up every column the blade has passed. The snow ahead keeps a clean cut face.
        void Clear(int step, float dt)
        {
            float lead = BladeFrontX();
            int most = int.MaxValue;
            if (step < PushStep)
            {
                // swinging in: the blade scoops up what it passes once it is down in the snow
                if (tipAt.Y > ScoopHeight) return;
                lead = Math.Min(lead, tipAt.X);
                most = Math.Max(1, (int)(ScoopSpeed * Size * dt));
            }
            int target = (int)Math.Floor(x + Dir * lead * Size) - S.Left;
            if (Dir > 0)
            {
                if (frontier > S.W) frontier = S.W;
                int to = Math.Min(target, S.W);
                if (to - frontier > most) to = frontier + most;
                for (int c = Math.Max(frontier, 0); c < to; c++) carried += S.TakeAll(c);
                if (to > frontier) frontier = to;
                S.Barrier = frontier;
            }
            else
            {
                if (frontier > S.W - 1) frontier = S.W - 1;
                int to = Math.Max(target, -1);
                if (frontier - to > most) to = frontier - most;
                for (int c = frontier; c > to; c--) carried += S.TakeAll(c);
                if (to < frontier) frontier = to;
                S.Barrier = frontier + 1;
            }
        }

        /// Throws the shovelful the way the blade was moving when it let go.
        void Toss(World w, V2 vel)
        {
            if (carried < 1f) { carried = 0f; return; }
            V2 c = Figure.BladeCenter;
            float lo = 120f * Scale, hi = 420f * Scale, speed = vel.Length;
            if (speed < 1e-3f) vel = new V2(-Dir * 0.4f * lo, -lo);
            else if (speed < lo) vel = vel * (lo / speed);
            else if (speed > hi) vel = vel * (hi / speed);
            if (vel.Y > -0.8f * lo) vel.Y = -0.8f * lo;        // always up and away
            int n = Math.Max(3, Math.Min(12, (int)(carried / (40f * Scale * Scale))));
            float each = carried / n;
            for (int i = 0; i < n; i++)
            {
                var p = new Tossed();
                p.Scale = Scale;
                p.R = Math.Min((float)Math.Sqrt(each / Math.PI), 0.09f * Size);
                p.X = c.X + (R01() - 0.5f) * 0.12f * Size;
                p.Y = c.Y - R01() * 0.08f * Size;
                p.VX = vel.X * (0.75f + 0.35f * R01()) + (R01() - 0.5f) * 40f * Scale;
                p.VY = vel.Y * (0.75f + 0.35f * R01()) - R01() * 30f * Scale;
                p.Life = 0.85f + 0.35f * R01();
                w.Tossed.Add(p);
            }
            carried = 0f;
        }

        static V2 ShoulderOf(float hipX, float hip, float lean)
        {
            return new V2(hipX, hip) + V2.Polar(90f - lean, ShoulderAt);
        }

        /// How far ahead of the figure the blade's leading edge is while pushing.
        static float BladeFrontX()
        {
            V2 rear = ShoulderOf(Dig.HipX, Dig.Hip, Dig.Lean) + V2.Polar(Dig.HandAngle, Dig.HandDist);
            V2 end = rear - V2.Polar(Dig.Phi, Dig.Grip);
            return end.X + V2.Polar(Dig.Phi, Handle).X + V2.Polar(Dig.Phi + BladeTilt, Blade).X;
        }

        /// Where a foot is during the walk cycle: planted while the body passes over it, then a quick step.
        V2 Foot(float phase)
        {
            phase -= (float)Math.Floor(phase);
            float half = WalkCycle * 0.25f * stride;
            if (phase < 0.5f) return new V2(half - 4f * half * phase, 0f);
            float s = (phase - 0.5f) * 2f;
            float e = s * s * (3f - 2f * s);
            return new V2(-half + 2f * half * e, 0.07f * (float)Math.Sin(Math.PI * s));
        }

        /// The middle joint of a two-bone limb reaching from a towards target. Real joints bend one
        /// way only: an elbow lets the forearm fold forward (bend = +1), a knee lets the shin fold
        /// back (bend = -1). Using that fixed direction means a joint can never flip between frames.
        static V2 Joint(V2 a, V2 target, float l1, float l2, float bend)
        {
            V2 d = target - a;
            float dist = MathX.Clamp(d.Length, Math.Abs(l1 - l2) + 1e-4f, l1 + l2 - 1e-4f);
            float cosA = MathX.Clamp((l1 * l1 + dist * dist - l2 * l2) / (2f * l1 * dist), -1f, 1f);
            double ang = Math.Atan2(d.Y, d.X) - bend * Math.Acos(cosA);
            return a + new V2((float)Math.Cos(ang), (float)Math.Sin(ang)) * l1;
        }

        /// The end of a bone of length len from joint towards target (the target itself if reachable).
        static V2 Reach(V2 joint, V2 target, float len)
        {
            V2 d = target - joint;
            float l = d.Length;
            return l < 1e-5f ? target : joint + d * (len / l);
        }

        /// How far the blade would sink below the ground with the handle's end here (0 if it clears).
        static float BladeSink(V2 end, float phi)
        {
            V2 blade = end + V2.Polar(phi, Handle);
            V2 tip = blade + V2.Polar(phi + BladeTilt, Blade);
            V2 back = blade + V2.Polar(phi + BladeTilt + 90f, BladeBack);
            return Math.Max(0f, -Math.Min(blade.Y, Math.Min(tip.Y, back.Y)));
        }

        /// The farthest along the shaft (from the rear hand) the other hand can hold and still reach.
        static float FarthestHold(V2 shoulder, V2 rear, V2 along)
        {
            V2 d = rear - shoulder;
            float r = 0.96f * (UpperArm + Forearm);      // never quite locked straight
            float b = V2.Dot(d, along);
            float disc = b * b - (V2.Dot(d, d) - r * r);
            return disc <= 0f ? 0f : -b + (float)Math.Sqrt(disc);
        }

        V2 ToScreen(V2 v)
        {
            float k = Size * pop;                        // it swells about the spot it stands on
            return new V2(x + Dir * v.X * k, S.Top - v.Y * k - StrokeWidth * k * 0.5f);
        }

        void Line(V2 a, V2 b)
        {
            StickFigure f = Figure;
            if (f.Lines >= StickFigure.MaxLines) return;
            f.A[f.Lines] = ToScreen(a);
            f.B[f.Lines] = ToScreen(b);
            f.Lines++;
        }

        /// Draws a working pose: both hands on the shovel, the feet wherever the walk has them.
        void Pose(Key k, bool walking)
        {
            Stance st;
            st.HipX = k.HipX;
            st.Hip = k.Hip;
            if (walking) st.Hip -= 0.012f * (1f - (float)Math.Cos(walk * 4.0 * Math.PI)) * 0.5f;
            st.Lean = k.Lean;
            st.RearAngle = k.HandAngle;
            st.RearDist = k.HandDist;
            st.FrontAngle = 0f;
            st.FrontDist = 0f;
            st.Phi = k.Phi;
            st.Grip = k.Grip;
            st.FootA = Foot(walk);
            st.FootB = Foot(walk + 0.5f);
            Draw(st, k.Spread);
        }

        /// Turns a stance into the lines the overlay draws. With spread >= 0 the front hand holds the
        /// shaft that far from the rear hand; with spread < 0 it is free, wherever the stance puts it.
        void Draw(Stance st, float spread)
        {
            var hip = new V2(st.HipX, st.Hip);
            V2 up = V2.Polar(90f - st.Lean, 1f);
            V2 neck = hip + up * Torso;
            V2 shoulder = hip + up * ShoulderAt;
            V2 head = hip + up * (Torso + HeadR);
            V2 footA = st.FootA, footB = st.FootB;
            V2 kneeA = Joint(hip, footA, Thigh, Shin, -1f);
            V2 kneeB = Joint(hip, footB, Thigh, Shin, -1f);

            // the shovel, held by the rear hand; the blade can't go through the ground, so if it
            // would, the hand lifts it just enough for the blade to skim the surface
            float phi = st.Phi;
            V2 along = V2.Polar(phi, 1f);
            V2 rear = shoulder + V2.Polar(st.RearAngle, st.RearDist);
            V2 end = rear - along * st.Grip;
            float sink = BladeSink(end, phi);
            if (sink > 0f) { rear.Y += sink; end.Y += sink; }
            V2 blade = end + along * Handle;
            V2 tip = blade + V2.Polar(phi + BladeTilt, Blade);
            V2 back = blade + V2.Polar(phi + BladeTilt + 90f, BladeBack);
            V2 bar = V2.Polar(phi + 90f, GripBar);

            // the other hand: on the shaft further down (but never further than it can reach), or free
            V2 front = spread >= 0f
                ? rear + along * Math.Max(0.02f, Math.Min(spread, FarthestHold(shoulder, rear, along)))
                : shoulder + V2.Polar(st.FrontAngle, st.FrontDist);
            V2 elbowR = Joint(shoulder, rear, UpperArm, Forearm, 1f);
            V2 elbowF = Joint(shoulder, front, UpperArm, Forearm, 1f);

            StickFigure f = Figure;
            f.Stroke = StrokeWidth * Size * pop;
            f.Lines = 0;
            Line(hip, neck);
            Line(hip, kneeA); Line(kneeA, footA);
            Line(hip, kneeB); Line(kneeB, footB);
            Line(shoulder, elbowR); Line(elbowR, Reach(elbowR, rear, Forearm));
            Line(shoulder, elbowF); Line(elbowF, Reach(elbowF, front, Forearm));
            Line(end, blade); Line(end - bar, end + bar);
            Line(blade, tip); Line(blade, back);
            f.Head = ToScreen(head);
            f.HeadRadius = HeadR * Size * pop - f.Stroke * 0.5f;
            f.BladeFront = ToScreen(tip).X;
            f.BladeCenter = ToScreen(blade + (tip - blade) * 0.5f);
            f.Left = x - 1.8f * Size;
            f.Right = x + 1.8f * Size;
            f.Top = S.Top - 2.1f * Size;
            f.Bottom = S.Top + 0.3f * Size;

            // the snow heaped on the blade
            f.SnowCount = 0;
            if (carried > 0.5f)
            {
                float r = MathX.Clamp((float)Math.Sqrt(carried / (3.0 * Math.PI)), 1.2f * Scale, 0.1f * Size);
                V2 normal = V2.Polar(phi + BladeTilt + 90f, 1f);
                for (int i = 0; i < 3; i++)
                {
                    float ri = i == 1 ? r : r * 0.8f;
                    V2 p = blade + (tip - blade) * (0.2f + 0.3f * i) + normal * ((ri + f.Stroke * 0.5f) / Size);
                    f.Snow[i] = ToScreen(p);
                    f.SnowR[i] = ri;
                    f.SnowCount++;
                }
            }

            // remember where everything ended up, so a blend can start from exactly here
            last = st;
            V2 toRear = rear - shoulder, toFront = front - shoulder;
            last.RearAngle = toRear.Angle;
            last.RearDist = toRear.Length;
            last.FrontAngle = toFront.Angle;
            last.FrontDist = toFront.Length;
            tipAt = tip;
            V2 mid = blade + (tip - blade) * 0.5f;
            bladeAt = new V2(x + Dir * mid.X * Size * pop, -mid.Y * Size * pop);
        }
    }
}
