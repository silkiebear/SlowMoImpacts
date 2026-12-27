using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// The rough shape of the active craft: one box per part. The prediction asks it two things: which parts would touch first
    /// when the craft meets something in a given direction, and how wide and how long the craft is along its motion.
    ///
    /// The boxes are kept in the frame of the root part (KSP's name for the craft's first part), so they stay valid while the
    /// craft moves and turns. A box is built from the world-aligned bounds of the part's colliders, which makes it larger than a
    /// part that sits at an angle; the mod then triggers slightly too early rather than too late.
    ///
    /// Measuring costs about 7 microseconds per part, so only a few parts are measured per physics step. The old shape stays in
    /// use until the new one is complete.
    /// </summary>
    internal sealed class CraftShape
    {
        /// <summary>Parts measured per physics step.</summary>
        private const int PartsPerStep = 16;

        /// <summary>
        /// Real seconds after which the shape is measured again even when no part was lost (gear, wings and panels move).
        /// </summary>
        private const float RefreshSeconds = 5f;

        /// <summary>One part's box in the root part's frame.</summary>
        private struct Box
        {
            /// <summary>Centre of the box in metres.</summary>
            internal Vector3 Centre;

            /// <summary>Half the box's size along each axis in metres.</summary>
            internal Vector3 Half;

            /// <summary>
            /// The part's tolerance and names. Tolerance is NoBreak for a part that was gone when it was its turn.
            /// </summary>
            internal WeakPart Part;
        }

        /// <summary>Reused list for the colliders of the part being measured.</summary>
        private static readonly List<Collider> colliderBuffer = new List<Collider>(16);

        /// <summary>The craft this shape belongs to.</summary>
        private Vessel vessel;

        /// <summary>Its root part; the boxes are relative to this part.</summary>
        private Part root;

        /// <summary>Its part count when the last measuring started.</summary>
        private int partCount = -1;

        /// <summary>The finished shape.</summary>
        private Box[] boxes = new Box[0];

        /// <summary>The finished shape fits the craft and its root part.</summary>
        private bool ready;

        /// <summary>Real time when the shape was finished.</summary>
        private float builtAt = -1000f;

        /// <summary>The parts being measured, or null when no measuring is going on.</summary>
        private Part[] toMeasure;

        /// <summary>The next part in <see cref="toMeasure"/>.</summary>
        private int cursor;

        /// <summary>The shape being measured; becomes <see cref="boxes"/> when complete.</summary>
        private Box[] measured;

        /// <summary>Time spent measuring in this scene, in Stopwatch ticks (for the "perf:" log line).</summary>
        internal long BuildTicks { get; private set; }

        /// <summary>The slowest single step, in Stopwatch ticks.</summary>
        internal long BuildMaxTicks { get; private set; }

        /// <summary>Number of physics steps in which something was measured.</summary>
        internal int BuildSteps { get; private set; }

        /// <summary>Number of boxes in the finished shape.</summary>
        internal int Count
        {
            get { return boxes.Length; }
        }

        /// <summary>Call once per physics step. Starts measuring when it is due and measures the next few parts.</summary>
        internal void Step(Vessel v)
        {
            if (v == null || v.parts == null || v.rootPart == null)
            {
                return;
            }
            bool otherFrame = v != vessel || v.rootPart != root;
            bool due = toMeasure == null && Time.realtimeSinceStartup - builtAt > RefreshSeconds;
            if (otherFrame || v.parts.Count != partCount || due)
            {
                if (otherFrame)
                {
                    // The boxes are relative to another part now. (After a mere loss of parts the old boxes still fit well
                    // enough.)
                    ready = false;
                }
                vessel = v;
                root = v.rootPart;
                partCount = v.parts.Count;
                toMeasure = v.parts.ToArray();
                measured = new Box[toMeasure.Length];
                cursor = 0;
            }
            if (toMeasure == null)
            {
                return;
            }

            long started = Stopwatch.GetTimestamp();
            int end = Math.Min(toMeasure.Length, cursor + PartsPerStep);
            for (; cursor < end; cursor++)
            {
                measured[cursor] = Measure(toMeasure[cursor], root.transform);
            }
            if (cursor >= toMeasure.Length)
            {
                boxes = measured;
                ready = true;
                builtAt = Time.realtimeSinceStartup;
                toMeasure = null;
                measured = null;
            }
            long ticks = Stopwatch.GetTimestamp() - started;
            BuildTicks += ticks;
            BuildMaxTicks = Math.Max(BuildMaxTicks, ticks);
            BuildSteps++;
        }

        /// <summary>Measures one part's box in the frame of the root part.</summary>
        private static Box Measure(Part part, Transform frame)
        {
            Box box = new Box { Part = WeakPart.None };
            if (part == null || part.gameObject == null)
            {
                return box; // destroyed since the measuring started; NoBreak makes the searches skip it
            }
            box.Part.Tolerance = Thresholds.PartTolerance(part);
            box.Part.Name = KspHelpers.PartName(part);
            box.Part.Title = KspHelpers.PartTitle(part);

            Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            bool any = false;
            colliderBuffer.Clear();
            part.gameObject.GetComponentsInChildren<Collider>(false, colliderBuffer);
            for (int c = 0; c < colliderBuffer.Count; c++)
            {
                Collider collider = colliderBuffer[c];
                if (collider == null || !collider.enabled || collider.isTrigger || collider is WheelCollider)
                {
                    continue; // nothing solid
                }
                if (collider.GetComponentInParent<Part>() != part)
                {
                    continue; // KSP can hang attached parts below this part's transform; those get boxes of their own
                }
                any = true;
                Vector3 centre = collider.bounds.center;
                Vector3 extents = collider.bounds.extents;
                for (int k = 0; k < 8; k++)
                {
                    // The eight corners of the bounds: each of the three bits of k picks the low or the high side of one axis.
                    Vector3 corner = new Vector3(
                        centre.x + ((k & 1) == 0 ? -extents.x : extents.x),
                        centre.y + ((k & 2) == 0 ? -extents.y : extents.y),
                        centre.z + ((k & 4) == 0 ? -extents.z : extents.z));
                    Vector3 local = frame.InverseTransformPoint(corner);
                    min = Vector3.Min(min, local);
                    max = Vector3.Max(max, local);
                }
            }
            if (!any)
            {
                // No solid collider: the part counts as a point.
                min = max = frame.InverseTransformPoint(part.transform.position);
            }
            box.Centre = (min + max) * 0.5f;
            box.Half = (max - min) * 0.5f;
            return box;
        }

        /// <summary>
        /// How far a box reaches along a direction, in metres from the craft's centre of mass.
        /// </summary>
        /// <param name="box">The box.</param>
        /// <param name="com">The centre of mass in the root part's frame.</param>
        /// <param name="d">The direction in the root part's frame, length 1.</param>
        private static float Reach(Box box, Vector3 com, Vector3 d)
        {
            return Vector3.Dot(box.Centre - com, d)
                + Mathf.Abs(box.Half.x * d.x) + Mathf.Abs(box.Half.y * d.y) + Mathf.Abs(box.Half.z * d.z);
        }

        /// <summary>
        /// Turns a world direction and the craft's centre of mass into the root part's frame. False when there is no usable shape
        /// for this craft yet.
        /// </summary>
        private bool ToLocal(Vessel v, Vector3 worldDirection, out Vector3 d, out Vector3 com)
        {
            d = new Vector3();
            com = new Vector3();
            if (!ready || v != vessel || root == null || boxes.Length == 0)
            {
                return false;
            }
            d = root.transform.InverseTransformDirection(worldDirection).normalized;
            com = root.transform.InverseTransformPoint(v.CoM);
            return true;
        }

        /// <summary>
        /// The weakest of the parts that can touch first when the craft meets something in this direction: those within <paramref
        /// name="band"/> metres of the craft's furthest point. A landing plane touches with its wheels, so a fragile part inside
        /// the fuselage must not lower the threshold.
        /// </summary>
        /// <returns>False when there is no usable shape yet.</returns>
        internal bool WeakestInFront(Vessel v, Vector3 worldDirection, float band, out WeakPart weakest)
        {
            weakest = WeakPart.None;
            Vector3 d;
            Vector3 com;
            if (!ToLocal(v, worldDirection, out d, out com))
            {
                return false;
            }
            float furthest = float.MinValue;
            for (int i = 0; i < boxes.Length; i++)
            {
                if (boxes[i].Part.Tolerance < Thresholds.NoBreak)
                {
                    furthest = Mathf.Max(furthest, Reach(boxes[i], com, d));
                }
            }
            for (int i = 0; i < boxes.Length; i++)
            {
                // "Weaker than the weakest so far" also skips the empty boxes, whose tolerance is NoBreak.
                if (boxes[i].Part.Tolerance < weakest.Tolerance && Reach(boxes[i], com, d) >= furthest - band)
                {
                    weakest = boxes[i].Part;
                }
            }
            return weakest.Tolerance < Thresholds.NoBreak;
        }

        /// <summary>The craft's size along its motion.</summary>
        /// <param name="v">The craft.</param>
        /// <param name="worldDirection">The direction of motion.</param>
        /// <param name="halfWidth">The largest distance in metres of a part from the line through the centre of mass.</param>
        /// <param name="front">How far in metres the craft reaches ahead of its centre of mass.</param>
        /// <returns>False when there is no usable shape yet.</returns>
        internal bool Profile(Vessel v, Vector3 worldDirection, out float halfWidth, out float front)
        {
            halfWidth = 0f;
            front = 0f;
            Vector3 d;
            Vector3 com;
            if (!ToLocal(v, worldDirection, out d, out com))
            {
                return false;
            }
            for (int i = 0; i < boxes.Length; i++)
            {
                Vector3 offset = boxes[i].Centre - com;
                Vector3 across = offset - d * Vector3.Dot(offset, d);
                halfWidth = Mathf.Max(halfWidth, across.magnitude + boxes[i].Half.magnitude);
                front = Mathf.Max(front, Reach(boxes[i], com, d));
            }
            return true;
        }
    }
}
