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
        // The astronaut is about .78 world units tall.
        private const float PlanetGap = 1.17f;
        private const float MaxAnchorX = 2.75f;
        private const float FirstLandingHeight = 2.06f;
        private const float FirstStarAngle = 45 * Mathf.Deg2Rad;
        private const float StarRimGap = .015f;

        private enum Layout
        {
            Nearby,
            Crossing,
            Fork,
            Shortcut
        }

        private sealed class Section
        {
            public readonly Planet Start;
            public readonly Planet End;
            public readonly Planet Branch;
            public readonly Planet OtherBranch;
            public readonly bool RequireShortcut;
            public readonly bool Intro;
            public (LaunchWindow first, LaunchWindow second) GateWindows;

            public Section(Planet start, Planet end, Planet branch = null, Planet otherBranch = null, bool requireShortcut = false, bool intro = false)
            {
                Start = start;
                End = end;
                Branch = branch;
                OtherBranch = otherBranch;
                RequireShortcut = requireShortcut;
                Intro = intro;
            }

            public float Floor => Start.Center.y - Clearance;
            public float Ceiling => End.Center.y + Clearance;
        }

        private readonly struct LaunchWindow
        {
            public readonly Planet From;
            public readonly Planet To;
            public readonly float ReverseAngle;
            public readonly float Angle;

            public LaunchWindow(Planet from, Planet to, float angle, float reverseAngle)
            {
                From = from;
                To = to;
                ReverseAngle = reverseAngle;
                Angle = angle;
            }
        }

        private const float AngleStep = 2 * Mathf.PI / AngleSamples;
        private const float GateEndMargin = .12f;
        private readonly List<Planet> model = new();
        private readonly List<(Section section, (LaunchWindow first, LaunchWindow second) windows)> rechecked = new();
        private readonly System.Random paletteRandom;
        private readonly FlightPath gatePath = new();
        private readonly FlightPath gateBefore = new();
        private readonly FlightPath gateAfter = new();
        private readonly float gateRadius;
        private readonly float gatePickupRadius;
        private readonly StarGate introGate;
        private readonly int gateInterval;
        private int sectionsUntilGate;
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
        public readonly List<StarGate> Gates = new();
        public bool StarsEnabled => gateRadius > 0;
        private Planet Frontier { get; set; }
        private float GateClearance => StarsEnabled ? StarGate.VisualExtent(gateRadius) + StarRimGap : 0;
        private float OrbitGateOffset => GateClearance + .005f;

        public Course(int seed, float width, FlightPhysics physics, float airLimit, float followOffset, float halfHeight, float gateRadius, float gatePickupRadius, int gateInterval)
        {
            random = new System.Random(seed);
            paletteRandom = new System.Random(seed ^ 0x48504F50);
            this.gateRadius = gateRadius;
            this.gatePickupRadius = Mathf.Max(OrbitGateOffset + .01f, gatePickupRadius);
            this.gateInterval = Mathf.Max(1, gateInterval);
            this.width = width;
            this.physics = physics;
            this.airLimit = airLimit;
            this.followOffset = followOffset;
            this.halfHeight = halfHeight;

            var start = new Planet(-.15f, 0, .94f, 0);
            var firstLanding = new Planet(2.50f, FirstLandingHeight, 1.22f, 1);
            Planets.Add(start);
            Planets.Add(firstLanding);
            model.AddRange(Planets);
            Frontier = firstLanding;
            if (StarsEnabled)
            {
                // Far above and to the right of the introductory approach. The protected
                // first-jump window runs below this spot, leaving the orbit to teach pickup.
                Vector2 center = OrbitGateCenter(firstLanding, FirstStarAngle);
                introGate = new StarGate(center, gateRadius, this.gatePickupRadius);
                Gates.Add(introGate);
            }

            var intro = new Section(start, firstLanding, intro: true);
            if (HasRoutes(intro, out _))
                verifiedSections.Add(intro);
            else
                Debug.LogWarning("ORBIT HOP: The current jump settings do not provide a wide first landing window.");
        }

        public void Prune(float fallLine, Planet current)
        {
            // Pruning affects the active world only. The generation model is retired at a
            // canonical frontier, so retries cannot change the candidate sequence.
            float gateFloor = fallLine - 1;
            for (int i = Planets.Count - 1; i >= 0; i--)
            {
                Planet item = Planets[i];
                if (item != current && item != Frontier && Top(item) + physics.AttractionRange < fallLine - 1)
                {
                    Object.Destroy(item.View);
                    Planets.RemoveAt(i);
                }
                else if (item == current || Top(item) >= fallLine)
                {
                    // A planet can be landed on above the line and then orbited below it.
                    gateFloor = Mathf.Min(gateFloor, Bottom(item));
                }
            }
            for (int i = Gates.Count - 1; i >= 0; i--)
            {
                StarGate gate = Gates[i];
                if (gate.Center.y + gate.PickupRadius < gateFloor)
                {
                    if (gate.View != null)
                        Object.Destroy(gate.View.gameObject);
                    Gates.RemoveAt(i);
                }
            }
        }

        public void Extend(float visibleTop, Planet current)
        {
            float playableTop = Mathf.Max(visibleTop, physics.UpperFlightHeight(current, airLimit));
            float target = Mathf.Max(visibleTop + 3.5f, playableTop + physics.AttractionRange);
            while (!generationBlocked && (Frontier.Center.y < target ||
                (StarsEnabled && verifiedSections.Count > 0 && verifiedSections[0].Floor - gatePickupRadius <= playableTop)))
            {
                if (!AddSection())
                {
                    // With unusual jump settings a verified frontier can be the end of the course.
                    // Finalize its gates against the now final layout.
                    generationBlocked = true;
                    FinalizeSections(float.PositiveInfinity);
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
                if (TrySection(start, NewAbove(start, x, Range(2.70f, 3.10f), Range(1.02f, 1.17f))))
                    return true;
            }

            // A smaller rise directly above the current anchor is reachable from either running
            // direction under the default settings, even near the sides of the board.
            if (TrySection(start, NewAbove(start, start.Center.x, 2.85f, 1.10f)))
                return true;
            return TrySection(start, NewAbove(start, start.Center.x * .85f, 3.05f, 1.04f));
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
                    return TrySection(start, NewAbove(start, sameSideX, Range(2.75f, 3.65f), Range(.74f, 1.25f)));

                case Layout.Crossing:
                    int opposite = x > 0 ? -1 : 1;
                    float acrossX = opposite * Range(.65f, MaxAnchorX);
                    return TrySection(start, NewAbove(start, acrossX, Range(2.35f, 3.70f), Range(.79f, 1.25f)));

                case Layout.Fork:
                    var left = NewAbove(start, Range(-2.70f, -1.40f), Range(1.90f, 2.55f), Range(.87f, 1.13f));
                    var right = NewAbove(start, Range(1.40f, 2.70f), Range(1.90f, 2.55f), Range(.87f, 1.13f));
                    float forkTop = Mathf.Max(Top(left), Top(right));
                    float meetingX = Range(-1.8f, 1.8f);
                    float meetingY = forkTop + Range(.79f, 1.54f);
                    float meetingRadius = Range(.78f, 1.16f);
                    meetingY = Mathf.Max(meetingY, Mathf.Max(MinimumCenterY(left, meetingX, meetingRadius),
                        MinimumCenterY(right, meetingX, meetingRadius)));
                    var meeting = NewPlanet(meetingX, meetingY, meetingRadius);
                    return TrySection(start, meeting, left, right);

                default:
                    float safeX = Mathf.Clamp(x + (random.Next(2) == 0 ? -1 : 1) * Range(1.85f, 2.90f), -MaxAnchorX, MaxAnchorX);
                    var safe = NewAbove(start, safeX, Range(1.85f, 2.38f), Range(1.07f, 1.25f));
                    float highX = Mathf.Clamp(x + Range(-1.23f, 1.23f), -MaxAnchorX, MaxAnchorX);
                    float highY = Mathf.Max(y + Range(3.60f, 4.45f), Top(safe) + .68f);
                    float highRadius = Range(.72f, .97f);
                    var high = NewPlanet(highX, Mathf.Max(highY, MinimumCenterY(safe, highX, highRadius)), highRadius);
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

            int originalCount = model.Count;
            if (branch != null)
                model.Add(branch);
            if (otherBranch != null)
                model.Add(otherBranch);
            model.Add(end);

            // Revalidate earlier windows that the new field can reach, even if its rim cannot.
            float lowestInfluence = Bottom(end) - physics.AttractionRange;
            if (branch != null)
                lowestInfluence = Mathf.Min(lowestInfluence, Bottom(branch) - physics.AttractionRange);
            if (otherBranch != null)
                lowestInfluence = Mathf.Min(lowestInfluence, Bottom(otherBranch) - physics.AttractionRange);

            var section = new Section(start, end, branch, otherBranch, requireShortcut);
            bool canClimb = HasRoutes(section, out var gateWindows);
            rechecked.Clear();
            for (int i = verifiedSections.Count - 1; canClimb && i >= 0; i--)
            {
                Section previous = verifiedSections[i];
                if (lowestInfluence <= previous.Ceiling)
                {
                    canClimb = HasRoutes(previous, out var revised);
                    rechecked.Add((previous, revised));
                }
            }

            if (!canClimb)
            {
                model.RemoveRange(originalCount, model.Count - originalCount);
                return false;
            }

            for (int i = originalCount; i < model.Count; i++)
            {
                model[i].Palette = paletteRandom.Next(3);
                Planets.Add(model[i]);
            }
            foreach (var entry in rechecked)
                entry.section.GateWindows = entry.windows;
            section.GateWindows = gateWindows;
            verifiedSections.Add(section);
            Frontier = end;

            // Future planets must have their bottom above this frontier's clearance.
            // Once their fields cannot reach a section, its gate and routes are final.
            FinalizeSections(Frontier.Center.y + Clearance - physics.AttractionRange);
            float modelFloor = verifiedSections.Count > 0 ? verifiedSections[0].Floor : Frontier.Center.y - Clearance;
            // Also keep any older rim that could be too close to a future candidate.
            float retainAbove = Mathf.Min(modelFloor - physics.AttractionRange, Frontier.Center.y + Clearance - PlanetGap);
            model.RemoveAll(item => Top(item) < retainAbove);
            return true;
        }

        private void FinalizeSections(float lowestFutureInfluence)
        {
            int count = 0;
            while (count < verifiedSections.Count && verifiedSections[count].Ceiling + GateClearance < lowestFutureInfluence)
            {
                Section section = verifiedSections[count++];
                if (section.Intro || !StarsEnabled)
                    continue;
                // Put an orbit pickup on just one of the fork choices (or on the safe
                // intermediate planet that a shortcut bypasses).
                StarGate orbitGate = TryPlaceOrbitGate(section, section.Branch) ??
                    TryPlaceOrbitGate(section, section.OtherBranch);
                if (orbitGate != null)
                    Gates.Add(orbitGate);

                if (sectionsUntilGate > 0)
                {
                    sectionsUntilGate--;
                    continue;
                }

                if (TryPlaceFlightGate(section, section.GateWindows.first, orbitGate) || TryPlaceFlightGate(section, section.GateWindows.second, orbitGate))
                    sectionsUntilGate = gateInterval - 1;
            }
            verifiedSections.RemoveRange(0, count);
        }

        private StarGate TryPlaceOrbitGate(Section section, Planet target)
        {
            if (target == null)
                return null;

            Vector2 away = target.Center - section.Start.Center;
            float farSide = Mathf.Atan2(away.y, away.x);
            for (int i = 0; i < 12; i++)
            {
                int offset = (i % 2 == 0 ? 1 : -1) * ((i + 1) / 2);
                Vector2 center = OrbitGateCenter(target, farSide + offset * (Mathf.PI / 6));
                if (center.y >= section.Floor && center.y <= section.Ceiling &&
                    Mathf.Abs(center.x) + StarGate.VisualExtent(gateRadius) <= width / 2 - .3f &&
                    ClearsPlanets(center) && ClearsGate(center, introGate))
                    return new StarGate(center, gateRadius, gatePickupRadius);
            }
            return null;
        }

        private Vector2 OrbitGateCenter(Planet planet, float angle) =>
            planet.Center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (planet.Radius + OrbitGateOffset);

        private bool TryPlaceFlightGate(Section section, LaunchWindow window, StarGate orbitGate)
        {
            return window.From != null &&
                (TryPlaceFlightGate(section, window, 1, window.Angle, orbitGate) || TryPlaceFlightGate(section, window, -1, window.ReverseAngle, orbitGate));
        }

        private bool TryPlaceFlightGate(Section section, LaunchWindow window, int direction, float angle, StarGate orbitGate)
        {
            // Only replay the center and its two adjacent angles from a proven launch window.
            // The candidates must be playable across all three sampled launch angles.
            FlightCamera camera = CameraFor(section);
            FlightBounds bounds = BoundsFor(section);
            FlightResult main = physics.Trace(window.From, angle, direction, model, airLimit, gatePath, camera, bounds);
            FlightResult before = physics.Trace(window.From, angle - AngleStep, direction, model, airLimit, gateBefore, camera, bounds);
            FlightResult after = physics.Trace(window.From, angle + AngleStep, direction, model, airLimit, gateAfter, camera, bounds);
            double duration = main.Time;
            if (main.Landing != window.To || before.Landing != window.To || after.Landing != window.To ||
                duration <= 2 * GateEndMargin || before.Time <= 2 * GateEndMargin || after.Time <= 2 * GateEndMargin)
                return false;

            // Prefer the center of the jump, then look toward either side of that midpoint.
            for (int i = 0; i < 5; i++)
            {
                double time = duration * (.5 + (i % 2 == 0 ? 1 : -1) * ((i + 1) / 2) * .1);
                if (time < GateEndMargin || time > duration - GateEndMargin)
                    continue;

                Vector2 center = gatePath.Position(time);
                if (center.y - StarGate.VisualExtent(gateRadius) <= FirstLandingHeight + Clearance ||
                    Mathf.Abs(center.x) + StarGate.VisualExtent(gateRadius) > width / 2 - .3f ||
                    !ClearsPlanets(center) || !ClearsGate(center, introGate) || !ClearsGate(center, orbitGate) ||
                    !gateBefore.Crosses(center, gateRadius * .85f, GateEndMargin, gateBefore.Duration - GateEndMargin) ||
                    !gateAfter.Crosses(center, gateRadius * .85f, GateEndMargin, gateAfter.Duration - GateEndMargin))
                    continue;

                Gates.Add(new StarGate(center, gateRadius, gatePickupRadius));
                return true;
            }
            return false;
        }

        private bool ClearsPlanets(Vector2 center)
        {
            // Fit the visible ring and flash. The larger pickup area can still reach an orbit.
            foreach (Planet item in model)
            {
                float gap = item.Radius + GateClearance;
                if ((item.Center - center).sqrMagnitude <= gap * gap)
                    return false;
            }
            return true;
        }

        private bool ClearsGate(Vector2 center, StarGate other)
        {
            float gap = gatePickupRadius * 2;
            return other == null || (other.Center - center).sqrMagnitude > gap * gap;
        }

        private bool BranchFits(Planet branch, Planet end, float previousCeiling, float nextFloor) =>
            Bottom(branch) > previousCeiling && Top(branch) < nextFloor && Fits(branch) && !Overlap(branch, end);

        private bool Fits(Planet candidate)
        {
            if (Mathf.Abs(candidate.Center.x) + candidate.Radius > width / 2 - .3f)
                return false;
            if (introGate != null)
            {
                float gap = candidate.Radius + GateClearance;
                if ((candidate.Center - introGate.Center).sqrMagnitude <= gap * gap)
                    return false;
            }
            foreach (Planet existing in model)
                if (Overlap(candidate, existing))
                    return false;
            return true;
        }

        private static bool Overlap(Planet a, Planet b)
        {
            float minDistance = a.Radius + b.Radius + PlanetGap;
            return (a.Center - b.Center).sqrMagnitude < minDistance * minDistance;
        }

        private bool HasRoutes(Section section, out (LaunchWindow first, LaunchWindow second) gateWindows)
        {
            gateWindows = default;
            var camera = CameraFor(section);
            var bounds = BoundsFor(section);

            bool Route(Planet from, Planet to, out LaunchWindow window)
            {
                // Arrival can reverse the orbit direction. Both directions need a playable exit.
                window = default;
                if (!HasWindow(from, to, 1, camera, bounds, out float angle) ||
                    !HasWindow(from, to, -1, camera, bounds, out float reverseAngle))
                    return false;
                window = new LaunchWindow(from, to, angle, reverseAngle);
                return true;
            }

            bool direct = section.Branch == null || section.RequireShortcut;
            if (direct && !Route(section.Start, section.End, out gateWindows.first))
                return false;
            if (section.Branch != null)
            {
                if (!Route(section.Start, section.Branch, out var branch) || !Route(section.Branch, section.End, out _))
                    return false;
                if (direct)
                    gateWindows.second = branch;
                else
                    gateWindows.first = branch;
            }
            if (section.OtherBranch != null &&
                (!Route(section.Start, section.OtherBranch, out gateWindows.second) || !Route(section.OtherBranch, section.End, out _)))
                return false;
            return true;
        }

        private FlightCamera CameraFor(Section section) =>
            new(Mathf.Max(halfHeight - 4.5f, section.Ceiling - followOffset), followOffset, halfHeight);

        private FlightBounds BoundsFor(Section section) => new(section.Floor, section.Ceiling, width / 2 - .3f);

        private bool HasWindow(Planet from, Planet to, int direction, FlightCamera camera, FlightBounds bounds, out float centerAngle)
        {
            int consecutive = 0;
            for (int i = 0; i < AngleSamples + RequiredSamples - 1; i++)
            {
                float angle = i * AngleStep;
                Vector2 normal = new(Mathf.Cos(angle), Mathf.Sin(angle));
                bool valid = direction * normal.x > 0 && bounds.Contains(from.Center + normal * from.Radius) &&
                    physics.Trace(from, angle, direction, model, airLimit, camera: camera, bounds: bounds).Landing == to;
                consecutive = valid ? consecutive + 1 : 0;
                if (consecutive >= RequiredSamples)
                {
                    centerAngle = (i - (RequiredSamples - 1) / 2) * AngleStep;
                    return true;
                }
            }
            centerAngle = 0;
            return false;
        }

        private static float Top(Planet planet) => planet.Center.y + planet.Radius;
        private static float Bottom(Planet planet) => planet.Center.y - planet.Radius;

        private Planet NewAbove(Planet lower, float x, float rise, float radius) =>
            NewPlanet(x, Mathf.Max(lower.Center.y + rise, MinimumCenterY(lower, x, radius)), radius);

        private static float MinimumCenterY(Planet lower, float x, float radius)
        {
            float distance = lower.Radius + radius + PlanetGap;
            float horizontal = x - lower.Center.x;
            // Keep a small margin when a proposal sits on the clearance boundary.
            return lower.Center.y + Mathf.Sqrt(Mathf.Max(0, distance * distance - horizontal * horizontal)) + .01f;
        }

        private Planet NewPlanet(float x, float y, float radius) => new(x, y, radius, 0);
        private float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
    }
}
