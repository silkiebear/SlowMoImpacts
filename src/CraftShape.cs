using System;
using System.Collections.Generic;
using UnityEngine;

namespace SlowMoImpacts
{
    // Shape of the active craft for the prediction (spec S2.2f and S2.4e, 11 Dec 2026): one box per part, in the frame of the
    // root part, built from the world bounds of the part's colliders (wheel colliders and triggers left out). A box around a
    // rotated collider is larger than the collider (I 70: errs towards triggering). Rebuilt a few parts per physics step
    // (PartsPerStep), started again when the part count or the root part changes and every RefreshSeconds, so no single step
    // pays for the whole craft. Until the first build is complete the callers fall back to the old rules (Ready false).
    internal sealed class CraftShape
    {
        internal const int PartsPerStep = 16;
        private const float RefreshSeconds = 5f; // 2 s until 0.2.3; 5 s since 0.3.1.1 (2e2: each rebuild step costs about 0.11 ms)

        private static readonly List<Collider> colliderBuffer = new List<Collider>(16);

        // Finished shape.
        private Vessel vessel;
        private Part root;
        private int partCount = -1;
        private int count;
        private Vector3[] centre = new Vector3[0];
        private Vector3[] half = new Vector3[0];
        private float[] tolerance = new float[0];
        private string[] names = new string[0];
        private bool ready;
        private float builtAt = -1000f;

        // Build in progress.
        private Part[] buildParts;
        private int buildCursor;
        private Vector3[] bCentre;
        private Vector3[] bHalf;
        private float[] bTolerance;
        private string[] bNames;
        private Part buildRoot;
        private bool building;

        // Timing of the builds (spec S9 line L24).
        internal long BuildTicks;
        internal long BuildMaxTicks;
        internal int BuildSteps;

        internal bool Ready
        {
            get { return ready; }
        }

        internal int Count
        {
            get { return count; }
        }

        // Called once per physics step for the active vessel. Starts or continues a build; cheap when nothing is due.
        internal void Step(Vessel v)
        {
            if (v == null || v.parts == null || v.rootPart == null)
            {
                return;
            }
            if (v != vessel || v.rootPart != root || v.parts.Count != partCount)
            {
                if (v != vessel || v.rootPart != root)
                {
                    ready = false; // another craft or another frame: the old boxes no longer fit
                }
                vessel = v;
                root = v.rootPart;
                partCount = v.parts.Count;
                StartBuild(v);
            }
            else if (!building && Time.realtimeSinceStartup - builtAt > RefreshSeconds)
            {
                StartBuild(v);
            }
            if (!building)
            {
                return;
            }
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            int end = Math.Min(buildParts.Length, buildCursor + PartsPerStep);
            Transform frame = buildRoot != null ? buildRoot.transform : null;
            for (int i = buildCursor; i < end; i++)
            {
                MeasurePart(buildParts[i], frame, i);
            }
            buildCursor = end;
            if (buildCursor >= buildParts.Length)
            {
                centre = bCentre;
                half = bHalf;
                tolerance = bTolerance;
                names = bNames;
                count = buildParts.Length;
                ready = frame != null;
                building = false;
                builtAt = Time.realtimeSinceStartup;
                buildParts = null;
            }
            long dt = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            BuildTicks += dt;
            BuildSteps++;
            if (dt > BuildMaxTicks)
            {
                BuildMaxTicks = dt;
            }
        }

        private void StartBuild(Vessel v)
        {
            buildParts = v.parts.ToArray();
            buildRoot = v.rootPart;
            buildCursor = 0;
            int n = buildParts.Length;
            bCentre = new Vector3[n];
            bHalf = new Vector3[n];
            bTolerance = new float[n];
            bNames = new string[n];
            building = true;
        }

        private void MeasurePart(Part p, Transform frame, int i)
        {
            bTolerance[i] = Thresholds.NoBreak;
            bNames[i] = "";
            if (p == null || frame == null || p.gameObject == null)
            {
                return;
            }
            // Landing gear count like every other part (owner, 11 Dec 2026): a gear leg can break too.
            bTolerance[i] = Thresholds.PartTolerance(p);
            bNames[i] = ImpactPredictor.PartName(p);
            Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            bool any = false;
            colliderBuffer.Clear();
            p.gameObject.GetComponentsInChildren<Collider>(false, colliderBuffer);
            for (int c = 0; c < colliderBuffer.Count; c++)
            {
                Collider col = colliderBuffer[c];
                if (col == null || !col.enabled || col.isTrigger || col is WheelCollider)
                {
                    continue;
                }
                // Child parts may hang below this part's transform (I 65); keep only this part's own colliders.
                if (col.GetComponentInParent<Part>() != p)
                {
                    continue;
                }
                Bounds b = col.bounds;
                Vector3 bc = b.center;
                Vector3 be = b.extents;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 corner = new Vector3(
                        bc.x + ((k & 1) == 0 ? -be.x : be.x),
                        bc.y + ((k & 2) == 0 ? -be.y : be.y),
                        bc.z + ((k & 4) == 0 ? -be.z : be.z));
                    Vector3 local = frame.InverseTransformPoint(corner);
                    min = Vector3.Min(min, local);
                    max = Vector3.Max(max, local);
                    any = true;
                }
            }
            if (!any)
            {
                Vector3 local = frame.InverseTransformPoint(p.transform.position);
                min = local;
                max = local;
            }
            bCentre[i] = (min + max) * 0.5f;
            bHalf[i] = (max - min) * 0.5f;
        }

        // How far each part reaches along a direction (local frame), measured from the craft's centre of mass.
        private float Reach(int i, Vector3 comLocal, Vector3 d)
        {
            Vector3 c = centre[i] - comLocal;
            Vector3 h = half[i];
            return Vector3.Dot(c, d) + Mathf.Abs(h.x * d.x) + Mathf.Abs(h.y * d.y) + Mathf.Abs(h.z * d.z);
        }

        // The weakest part among those within `band` metres of the craft's furthest point along worldDir (the parts that can
        // touch first when the craft meets something in that direction). False when the shape is not ready.
        internal bool BandWeakest(Vessel v, Vector3 worldDir, float band, out float weakestTolerance, out string weakestName)
        {
            weakestTolerance = Thresholds.NoBreak;
            weakestName = "";
            if (!ready || v != vessel || root == null || count == 0)
            {
                return false;
            }
            Transform frame = root.transform;
            Vector3 d = frame.InverseTransformDirection(worldDir).normalized;
            Vector3 com = frame.InverseTransformPoint(v.CoM);
            float lead = float.MinValue;
            for (int i = 0; i < count; i++)
            {
                if (tolerance[i] >= Thresholds.NoBreak)
                {
                    continue;
                }
                float r = Reach(i, com, d);
                if (r > lead)
                {
                    lead = r;
                }
            }
            if (lead == float.MinValue)
            {
                return false;
            }
            float limit = lead - band;
            for (int i = 0; i < count; i++)
            {
                if (tolerance[i] >= Thresholds.NoBreak || tolerance[i] >= weakestTolerance)
                {
                    continue;
                }
                if (Reach(i, com, d) >= limit)
                {
                    weakestTolerance = tolerance[i];
                    weakestName = names[i];
                }
            }
            return weakestTolerance < Thresholds.NoBreak;
        }

        // Half-width of the craft across a direction of motion (largest distance of a part box from the line through the
        // centre of mass), and how far the craft reaches ahead of its centre of mass along that motion. False when not ready.
        internal bool Profile(Vessel v, Vector3 worldDir, out float halfWidth, out float front)
        {
            halfWidth = 0f;
            front = 0f;
            if (!ready || v != vessel || root == null || count == 0)
            {
                return false;
            }
            Transform frame = root.transform;
            Vector3 d = frame.InverseTransformDirection(worldDir).normalized;
            Vector3 com = frame.InverseTransformPoint(v.CoM);
            for (int i = 0; i < count; i++)
            {
                Vector3 c = centre[i] - com;
                Vector3 across = c - d * Vector3.Dot(c, d);
                float w = across.magnitude + half[i].magnitude;
                if (w > halfWidth)
                {
                    halfWidth = w;
                }
                float f = Reach(i, com, d);
                if (f > front)
                {
                    front = f;
                }
            }
            return true;
        }
    }
}
