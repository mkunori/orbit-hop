using System;
using System.Collections.Generic;
using UnityEngine;

namespace OrbitHop
{
    internal sealed class Planet
    {
        public readonly Vector2 Center;
        public readonly float Radius;
        public int Palette;
        public GameObject View;

        public Planet(float x, float y, float radius, int palette)
        {
            Center = new Vector2(x, y);
            Radius = radius;
            Palette = palette;
        }
    }

    internal sealed class StarGate
    {
        public const float SpriteRingRadius = .78f;
        public const float FlashExpansion = .08f;

        // GatePixel is transparent beyond normalized radius 1, even during a flash.
        public static float VisualExtent(float radius) => radius * (1 + FlashExpansion) / SpriteRingRadius;

        public readonly Vector2 Center;
        public readonly float Radius;
        public readonly float PickupRadius;
        public SpriteRenderer View;
        public bool Collected;
        public float CollectedFlashUntil;

        public StarGate(Vector2 center, float radius, float pickupRadius)
        {
            Center = center;
            Radius = radius;
            PickupRadius = pickupRadius;
        }
    }

    internal static class OrbitArc
    {
        private const float Turn = 2 * Mathf.PI;

        public static bool Touches(Planet planet, float startAngle, float sweep, Vector2 start, Vector2 end, StarGate gate)
        {
            Vector2 toGate = gate.Center - planet.Center;
            float distance = toGate.magnitude;
            if (Mathf.Abs(distance - planet.Radius) > gate.PickupRadius)
                return false;

            // Endpoints cover arcs that run out before reaching the radially closest point.
            float pickupSquared = gate.PickupRadius * gate.PickupRadius;
            if ((gate.Center - start).sqrMagnitude <= pickupSquared || (gate.Center - end).sqrMagnitude <= pickupSquared)
                return true;

            float travel = Mathf.Abs(sweep);
            if (travel == 0)
                return false;
            if (travel >= Turn)
                return true;
            float closestAngle = Mathf.Atan2(toGate.y, toGate.x);
            float toClosest = Mathf.Repeat((closestAngle - startAngle) * Mathf.Sign(sweep), Turn);
            return toClosest <= travel;
        }
    }

    internal readonly struct FlightCamera
    {
        public readonly float Y;
        public readonly float FollowOffset;
        public readonly float HalfHeight;

        public FlightCamera(float y, float followOffset, float halfHeight)
        {
            Y = y;
            FollowOffset = followOffset;
            HalfHeight = halfHeight;
        }

        public float FallLine(float peak) => Mathf.Max(Y, peak - FollowOffset) - HalfHeight;
    }

    internal readonly struct FlightBounds
    {
        private readonly float minY;
        private readonly float maxY;
        private readonly float maxAbsX;

        public FlightBounds(float minY, float maxY, float maxAbsX)
        {
            this.minY = minY;
            this.maxY = maxY;
            this.maxAbsX = maxAbsX;
        }

        public bool Contains(Vector2 position) =>
            position.y >= minY && position.y < maxY && Mathf.Abs(position.x) < maxAbsX;
    }

    internal readonly struct FlightResult
    {
        public readonly Planet Landing;
        public readonly double Time;
        public readonly bool Fell;

        public FlightResult(Planet landing, double time, bool fell)
        {
            Landing = landing;
            Time = time;
            Fell = fell;
        }
    }

    internal sealed class FlightPath
    {
        private readonly List<Sample> samples = new(128);

        public double Duration => samples[^1].Time;

        private readonly struct Sample
        {
            public readonly double Time;
            public readonly Vector2 Position;
            public readonly Vector2 Velocity;
            public readonly float Peak;

            public Sample(double time, Vector2 position, Vector2 velocity, float peak)
            {
                Time = time;
                Position = position;
                Velocity = velocity;
                Peak = peak;
            }
        }

        public void Begin(Vector2 position, Vector2 velocity)
        {
            samples.Clear();
            Add(0, position, velocity, position.y);
        }

        public void Add(double time, Vector2 position, Vector2 velocity, float peak) =>
            samples.Add(new Sample(time, position, velocity, peak));

        public Vector2 Position(double time) => At(time).Position;
        public Vector2 Velocity(double time) => At(time).Velocity;
        public float Peak(double time) => At(time).Peak;

        public bool Crosses(Vector2 center, float radius, double from, double to)
        {
            if (to <= from)
                return false;

            float squaredRadius = radius * radius;
            Vector2 start = Position(from);
            for (int i = SampleAtOrBefore(from) + 1; i < samples.Count && samples[i].Time < to; i++)
            {
                Vector2 end = samples[i].Position;
                if (SegmentDistanceSquared(start, end, center) <= squaredRadius)
                    return true;
                start = end;
            }
            return SegmentDistanceSquared(start, Position(to), center) <= squaredRadius;
        }

        private static float SegmentDistanceSquared(Vector2 start, Vector2 end, Vector2 point)
        {
            Vector2 delta = end - start;
            float length = delta.sqrMagnitude;
            float at = length > 0 ? Mathf.Clamp01(Vector2.Dot(point - start, delta) / length) : 0;
            return (point - (start + delta * at)).sqrMagnitude;
        }

        private int SampleAtOrBefore(double time)
        {
            int low = 0;
            int high = samples.Count;
            while (high - low > 1)
            {
                int middle = (low + high) / 2;
                if (samples[middle].Time <= time)
                    low = middle;
                else
                    high = middle;
            }
            return low;
        }

        private Sample At(double time)
        {
            int low = SampleAtOrBefore(time);
            if (time <= 0 || low == samples.Count - 1)
                return samples[low];

            Sample from = samples[low];
            Sample to = samples[low + 1];
            float blend = (float)((time - from.Time) / (to.Time - from.Time));
            Vector2 position = Vector2.LerpUnclamped(from.Position, to.Position, blend);
            return new Sample(time, position, Vector2.LerpUnclamped(from.Velocity, to.Velocity, blend),
                Mathf.Max(from.Peak, position.y));
        }
    }

    internal readonly struct FlightPhysics
    {
        private const double Step = 1.0 / 120;
        private const double TimeEpsilon = .000002;
        private const float ReleaseClearance = .001f;
        private const double ContactTolerance = 1e-8;
        private readonly float jumpSpeed;
        private readonly float gravity;
        private readonly float attractionStrength;

        public readonly float AttractionRange;

        public FlightPhysics(float jumpSpeed, float gravity, float attractionRange, float attractionStrength)
        {
            this.jumpSpeed = jumpSpeed;
            this.gravity = gravity;
            this.attractionStrength = Mathf.Max(0, attractionStrength);
            AttractionRange = this.attractionStrength > 0 ? Mathf.Max(0, attractionRange) : 0;
        }

        public float UpperFlightHeight(Planet source, float limit)
        {
            float upwardAcceleration = (AttractionRange > 0 ? attractionStrength : 0) - gravity;
            float time = upwardAcceleration < 0 ? Mathf.Min(limit, -jumpSpeed / upwardAcceleration) : limit;
            // Include one integration step of headroom for the swept launch segment.
            return source.Center.y + source.Radius + jumpSpeed * (time + (float)Step) +
                .5f * upwardAcceleration * time * time;
        }

        public FlightResult Trace(Planet source, float angle, int direction, IReadOnlyList<Planet> planets,
            double limit, FlightPath path = null, FlightCamera camera = default, FlightBounds? bounds = null)
        {
            var normal = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            Vector2 position = source.Center + normal * source.Radius;
            Vector2 velocity = new Vector2(-normal.y, normal.x) * (direction * jumpSpeed);
            path?.Begin(position, velocity);
            double time = 0;
            float peak = position.y;
            if (bounds.HasValue && !bounds.Value.Contains(position))
                return new FlightResult(null, 0, false);
            bool released = false;
            int step = 1;
            while (time < limit)
            {
                double gridEnd = step * Step;
                double stepEnd = Math.Min(gridEnd, limit);
                double interval = stepEnd - time;
                Vector2 acceleration = Acceleration(position, planets, released ? null : source);
                float duration = (float)(gridEnd - time);
                // A short preview or the air limit clips the same segment that a longer trace would use.
                Vector2 move = (velocity + acceleration * (.5f * duration)) * (float)interval;

                // Split the step at the outward crossing. Collision and attraction both
                // unlock there, and the following step still begins on the same time grid.
                double exit = released ? double.PositiveInfinity :
                    CircleCrossing(position, move, source, source.Radius + ReleaseClearance, true);
                bool releasesNow = exit <= 1;
                if (releasesNow)
                {
                    interval *= exit;
                    move *= (float)exit;
                }

                double impact = 1;
                Planet landing = null;
                for (int i = 0; i < planets.Count; i++)
                {
                    Planet planet = planets[i];
                    if (!released && planet == source)
                        continue;
                    double contact = CircleCrossing(position, move, planet, planet.Radius, false);
                    if (contact <= impact && (landing == null || contact < impact))
                    {
                        impact = contact;
                        landing = planet;
                    }
                }

                double fall = FallFraction(position.y, move.y, peak, camera);
                bool fell = fall <= 1 && (landing == null || (impact - fall) * interval > TimeEpsilon);
                double fraction = fell ? fall : impact;
                position += move * (float)fraction;
                velocity += acceleration * (float)(interval * fraction);
                time = fraction == 1 && (!releasesNow || exit == 1) ? stepEnd : time + interval * fraction;
                peak = Mathf.Max(peak, position.y);
                if (bounds.HasValue && !bounds.Value.Contains(position))
                    return new FlightResult(null, time, false);
                path?.Add(time, position, velocity, peak);
                if (fell || landing != null)
                    return new FlightResult(fell ? null : landing, time, fell);

                if (releasesNow)
                    released = true;
                if (time >= stepEnd)
                    step++;
            }

            return new FlightResult(null, limit, false);
        }

        private Vector2 Acceleration(Vector2 position, IReadOnlyList<Planet> planets, Planet excluded)
        {
            Vector2 pull = Vector2.zero;
            if (AttractionRange > 0)
            {
                for (int i = 0; i < planets.Count; i++)
                {
                    Planet planet = planets[i];
                    if (planet == excluded)
                        continue;
                    Vector2 offset = planet.Center - position;
                    float reach = planet.Radius + AttractionRange;
                    float squaredDistance = offset.sqrMagnitude;
                    if (squaredDistance >= reach * reach || squaredDistance <= 0)
                        continue;

                    float distance = Mathf.Sqrt(squaredDistance);
                    float weight = Mathf.Clamp01((reach - distance) / AttractionRange);
                    weight = weight * weight * (3 - 2 * weight);
                    pull += offset * (weight * attractionStrength / distance);
                }
                pull = Vector2.ClampMagnitude(pull, attractionStrength);
            }
            return pull + Vector2.down * gravity;
        }

        private static double FallFraction(float height, float rise, float peak, FlightCamera camera)
        {
            if (camera.HalfHeight <= 0)
                return double.PositiveInfinity;

            float line = camera.FallLine(peak);
            if (height < line)
                return 0;
            // Within a step height is linear. During a descent the camera remains fixed.
            if (rise >= 0 || height + rise > line)
                return double.PositiveInfinity;
            return Math.Min(1, ((double)line - height) / rise);
        }

        // Each integrated segment is swept against the rim, including fast or grazing hits.
        private static double CircleCrossing(Vector2 position, Vector2 move, Planet planet, float radius, bool exit)
        {
            double x = (double)position.x - planet.Center.x;
            double y = (double)position.y - planet.Center.y;
            double dx = move.x;
            double dy = move.y;
            if (!exit && (Math.Abs(x) > radius + Math.Abs(dx) + ContactTolerance ||
                Math.Abs(y) > radius + Math.Abs(dy) + ContactTolerance))
                return double.PositiveInfinity;

            double c = x * x + y * y - (double)radius * radius;
            if (!exit && c <= 0)
                return 0;
            double a = dx * dx + dy * dy;
            double b = x * dx + y * dy;
            if (a <= 0 || (!exit && b >= 0))
                return double.PositiveInfinity;

            double discriminant = b * b - a * c;
            if (discriminant < 0)
                return double.PositiveInfinity;

            double root = (-b + (exit ? 1 : -1) * Math.Sqrt(discriminant)) / a;
            return root >= 0 && root <= 1 + ContactTolerance ? Math.Min(1, root) : double.PositiveInfinity;
        }
    }
}
