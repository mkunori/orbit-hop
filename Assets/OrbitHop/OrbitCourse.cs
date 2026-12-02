using System.Collections.Generic;
using UnityEngine;

namespace OrbitHop
{
    internal sealed class Course
    {
        private const int AngleSamples = 144;
        private const int RequiredSamples = 5;
        private const int RandomAttempts = 16;
        private const float Clearance = .55f;
        private const float PlanetGap = .12f;
        private const float MaxAnchorX = 2.75f;

        private enum Layout
        {
            Nearby,
            Crossing,
            Fork,
            Shortcut
        }

        private readonly struct Section
        {
            public readonly Planet Start;
            public readonly Planet End;
            public readonly Planet Branch;
            public readonly Planet OtherBranch;
            public readonly bool RequireShortcut;

            public Section(Planet start, Planet end, Planet branch = null, Planet otherBranch = null, bool requireShortcut = false)
            {
                Start = start;
                End = end;
                Branch = branch;
                OtherBranch = otherBranch;
                RequireShortcut = requireShortcut;
            }

            public float Floor => Start.Center.y - Clearance;
            public float Ceiling => End.Center.y + Clearance;

            public bool HasPlayableSource(float fallLine, Planet current) =>
                CanLaunch(Start, fallLine, current) || CanLaunch(Branch, fallLine, current) ||
                CanLaunch(OtherBranch, fallLine, current);

            private static bool CanLaunch(Planet planet, float fallLine, Planet current) =>
                planet != null && (planet == current || Top(planet) >= fallLine);
        }

        private readonly System.Random random;
        private readonly float width;
        private readonly FlightPhysics physics;
        private readonly float airLimit;
        private readonly float followOffset;
        private readonly float halfHeight;
        private readonly List<Section> verifiedSections = new();
        private int nearbyStepsRemaining;
        private bool generationBlocked;

        public readonly List<Planet> Planets = new();
        public Planet Frontier { get; private set; }

        public Course(int seed, float width, FlightPhysics physics, float airLimit, float followOffset, float halfHeight)
        {
            random = new System.Random(seed);
            this.width = width;
            this.physics = physics;
            this.airLimit = airLimit;
            this.followOffset = followOffset;
            this.halfHeight = halfHeight;

            var start = new Planet(-.15f, 0, .94f, 0);
            var firstLanding = new Planet(2.22f, 2.06f, 1.22f, 1);
            Planets.Add(start);
            Planets.Add(firstLanding);
            Frontier = firstLanding;

            var intro = new Section(start, firstLanding);
            if (HasRoutes(intro))
                verifiedSections.Add(intro);
            else
                Debug.LogWarning("ORBIT HOP: The current jump settings do not provide a wide first landing window.");
        }

        public void Prune(float fallLine, Planet current)
        {
            // Keep fields that still reach a valid route even if their rims are off screen.
            float keepAbove = fallLine - 1;
            for (int i = verifiedSections.Count - 1; i >= 0; i--)
            {
                Section section = verifiedSections[i];
                if (!section.HasPlayableSource(fallLine, current))
                    verifiedSections.RemoveAt(i);
                else
                    keepAbove = Mathf.Min(keepAbove, section.Floor);
            }

            for (int i = Planets.Count - 1; i >= 0; i--)
            {
                Planet item = Planets[i];
                if (item != current && item != Frontier && Top(item) + physics.AttractionRange < keepAbove)
                {
                    Object.Destroy(item.View);
                    Planets.RemoveAt(i);
                }
            }
        }

        public void Extend(float visibleTop)
        {
            while (!generationBlocked && Frontier.Center.y < visibleTop + 3.5f)
            {
                if (!AddSection())
                {
                    generationBlocked = true;
                    Debug.LogWarning("ORBIT HOP: No verified continuation with the current jump settings. Check jump speed, gravity and air limit.");
                }
            }
        }

        private bool AddSection()
        {
            Planet start = Frontier;
            // Nearby sections form short runs on one side. Keep the chosen layout across
            // retries so easier layouts don't crowd out the forks and shortcuts.
            bool continuingNearby = nearbyStepsRemaining > 0;
            var layout = continuingNearby ? Layout.Nearby : (Layout)random.Next(4);
            for (int i = 0; i < RandomAttempts; i++)
            {
                if (!TryRandomSection(start, layout))
                    continue;

                if (layout == Layout.Nearby)
                    nearbyStepsRemaining = continuingNearby ? nearbyStepsRemaining - 1 : random.Next(1, 3);
                return true;
            }

            if (continuingNearby)
                nearbyStepsRemaining--;

            // A conservative randomized step can still give different starts when the chosen
            // layout has no valid placement near the first fixed landing.
            for (int i = 0; i < 4; i++)
            {
                float x = Mathf.Clamp(start.Center.x + Range(-.28f, .28f), -MaxAnchorX, MaxAnchorX);
                if (TrySection(start, NewPlanet(x, start.Center.y + Range(2.44f, 2.78f), Range(1.06f, 1.20f))))
                    return true;
            }

            // A smaller rise directly above the current anchor is reachable from either running
            // direction under the default settings, even near the sides of the board.
            if (TrySection(start, NewPlanet(start.Center.x, start.Center.y + 2.45f, 1.15f)))
                return true;
            return TrySection(start, NewPlanet(start.Center.x * .85f, start.Center.y + 3.05f, 1.12f));
        }

        private bool TryRandomSection(Planet start, Layout layout)
        {
            float x = start.Center.x;
            float y = start.Center.y;
            switch (layout)
            {
                case Layout.Nearby:
                    float sameSideX = x < 0
                        ? Mathf.Clamp(x + Range(-.85f, .85f), -MaxAnchorX, -.25f)
                        : Mathf.Clamp(x + Range(-.85f, .85f), .25f, MaxAnchorX);
                    return TrySection(start, NewPlanet(sameSideX, y + Range(2.00f, 3.65f), Range(.74f, 1.25f)));

                case Layout.Crossing:
                    int opposite = x > 0 ? -1 : 1;
                    float acrossX = opposite * Range(.65f, MaxAnchorX);
                    return TrySection(start, NewPlanet(acrossX, y + Range(2.35f, 3.70f), Range(.79f, 1.25f)));

                case Layout.Fork:
                    var left = NewPlanet(Range(-2.70f, -1.40f), y + Range(1.90f, 2.55f), Range(.87f, 1.13f));
                    var right = NewPlanet(Range(1.40f, 2.70f), y + Range(1.90f, 2.55f), Range(.87f, 1.13f));
                    float forkTop = Mathf.Max(Top(left), Top(right));
                    var meeting = NewPlanet(Range(-1.8f, 1.8f), forkTop + Range(.79f, 1.54f), Range(.78f, 1.16f));
                    return TrySection(start, meeting, left, right);

                default:
                    float safeX = Mathf.Clamp(x + (random.Next(2) == 0 ? -1 : 1) * Range(1.60f, 2.65f), -MaxAnchorX, MaxAnchorX);
                    var safe = NewPlanet(safeX, y + Range(1.85f, 2.33f), Range(1.07f, 1.25f));
                    float highX = Mathf.Clamp(x + Range(-1.23f, 1.23f), -MaxAnchorX, MaxAnchorX);
                    var high = NewPlanet(highX, Mathf.Max(y + Range(3.60f, 4.55f), Top(safe) + .68f), Range(.72f, .97f));
                    return TrySection(start, high, safe, requireShortcut: true);
            }
        }

        private bool TrySection(Planet start, Planet end, Planet branch = null, Planet otherBranch = null,
            bool requireShortcut = false)
        {
            float previousCeiling = start.Center.y + Clearance;
            float nextFloor = end.Center.y - Clearance;
            if (Bottom(end) <= previousCeiling || !Fits(end) ||
                (branch != null && !BranchFits(branch, end, previousCeiling, nextFloor)) ||
                (otherBranch != null && (!BranchFits(otherBranch, end, previousCeiling, nextFloor) || Overlap(otherBranch, branch))))
                return false;

            int originalCount = Planets.Count;
            if (branch != null)
                Planets.Add(branch);
            if (otherBranch != null)
                Planets.Add(otherBranch);
            Planets.Add(end);

            // A passing trajectory never rises above its section ceiling. A newly added
            // field below that ceiling can bend the trajectory even if its rim is above it.
            float lowestInfluence = Bottom(end) - physics.AttractionRange;
            if (branch != null)
                lowestInfluence = Mathf.Min(lowestInfluence, Bottom(branch) - physics.AttractionRange);
            if (otherBranch != null)
                lowestInfluence = Mathf.Min(lowestInfluence, Bottom(otherBranch) - physics.AttractionRange);

            var section = new Section(start, end, branch, otherBranch, requireShortcut);
            bool canClimb = HasRoutes(section);
            for (int i = verifiedSections.Count - 1; canClimb && i >= 0; i--)
            {
                Section previous = verifiedSections[i];
                if (lowestInfluence <= previous.Ceiling)
                    canClimb = HasRoutes(previous);
            }

            if (canClimb)
            {
                Frontier = end;
                verifiedSections.Add(section);
                return true;
            }

            Planets.RemoveRange(originalCount, Planets.Count - originalCount);
            return false;
        }

        private bool BranchFits(Planet branch, Planet end, float previousCeiling, float nextFloor) =>
            Bottom(branch) > previousCeiling && Top(branch) < nextFloor && Fits(branch) && !Overlap(branch, end);

        private bool Fits(Planet candidate)
        {
            if (Mathf.Abs(candidate.Center.x) + candidate.Radius > width / 2 - .3f)
                return false;
            foreach (Planet existing in Planets)
                if (Overlap(candidate, existing))
                    return false;
            return true;
        }

        private static bool Overlap(Planet a, Planet b)
        {
            float minDistance = a.Radius + b.Radius + PlanetGap;
            return (a.Center - b.Center).sqrMagnitude < minDistance * minDistance;
        }

        private bool HasRoutes(Section section)
        {
            return ((section.Branch != null && !section.RequireShortcut) || HasWindows(section.Start, section.End, section)) &&
                (section.Branch == null || BranchConnects(section.Branch, section)) &&
                (section.OtherBranch == null || BranchConnects(section.OtherBranch, section));
        }

        private bool BranchConnects(Planet branch, Section section) =>
            HasWindows(section.Start, branch, section) && HasWindows(branch, section.End, section);

        private bool HasWindows(Planet from, Planet to, Section section)
        {
            // Arrival can reverse the orbit direction. Both directions need a playable exit.
            float cameraY = Mathf.Max(halfHeight - 4.5f, section.Ceiling - followOffset);
            var camera = new FlightCamera(cameraY, followOffset, halfHeight);
            return HasWindow(from, to, 1, section, camera) && HasWindow(from, to, -1, section, camera);
        }

        private bool HasWindow(Planet from, Planet to, int direction, Section section, FlightCamera camera)
        {
            var bounds = new FlightBounds(section.Floor, section.Ceiling, width / 2 - .3f);
            int consecutive = 0;
            for (int i = 0; i < AngleSamples + RequiredSamples - 1; i++)
            {
                float angle = i * (2 * Mathf.PI / AngleSamples);
                bool valid = false;
                if (from.Center.y + Mathf.Sin(angle) * from.Radius >= section.Floor && direction * Mathf.Cos(angle) > 0)
                {
                    FlightResult flight = physics.Trace(from, angle, direction, Planets, airLimit, camera: camera, bounds: bounds);
                    valid = flight.Landing == to;
                }
                consecutive = valid ? consecutive + 1 : 0;
                if (consecutive >= RequiredSamples)
                    return true;
            }
            return false;
        }

        private static float Top(Planet planet) => planet.Center.y + planet.Radius;
        private static float Bottom(Planet planet) => planet.Center.y - planet.Radius;

        private Planet NewPlanet(float x, float y, float radius) => new(x, y, radius, random.Next(3));
        private float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
    }
}
