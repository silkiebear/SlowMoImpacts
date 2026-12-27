using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// Hands KSP the hard contacts that it would ignore during slow motion.
    ///
    /// The problem: KSP damages a part only when a contact involves the part's main collider (Part.CheckCollision). A part can
    /// have further colliders, for example around an engine nozzle. At normal speed a fast part moves metres in one physics step,
    /// so its main collider is in the first contact too. In slow motion a step is up to 20 times shorter: only the outermost
    /// collider touches, KSP ignores the contact, and the part survives a hit that destroys it at normal speed. In tests an engine
    /// came through a hit at more than 300 m/s this way.
    ///
    /// How: during slow motion, such a contact is passed to Part.HandleCollision, which applies KSP's own rules (crash tolerance,
    /// mass of the other side) and destroys the part when they say so. It can be switched off with the key hullDamage in the
    /// settings file.
    /// </summary>
    internal static class SecondaryHit
    {
        /// <summary>Game speeds below this count as slowed.</summary>
        private const float Slowed = 0.999f;

        /// <summary>
        /// Passes the contact to KSP's damage rule when KSP ignores it only because slow motion keeps the main collider out of it.
        /// Returns true when it did.
        /// </summary>
        /// <param name="part">The part that was touched.</param>
        /// <param name="otherPart">The part it touched, or null for a surface.</param>
        /// <param name="collision">Unity's description of the contact.</param>
        /// <param name="bound">The highest speed that was possible (see SlowMoController.ContactBound).</param>
        internal static bool Pass(Part part, Part otherPart, Collision collision, float bound)
        {
            if (!Settings.HullDamageOn || !WarpControl.InSession || Time.timeScale >= Slowed)
            {
                return false;
            }
            if (part.State == PartStates.DEAD || part.State == PartStates.PLACEMENT || part.State == PartStates.CARGO)
            {
                return false;
            }
            Vessel vessel = part.vessel;
            // While the counter runs, KSP ignores all collisions of the vessel (see RampGuard).
            if (vessel == null || vessel.IgnoreCollisionsFrames > 0 || part.collider == null)
            {
                return false;
            }
            if (otherPart != null && otherPart.vessel == vessel)
            {
                return false;
            }
            float speed = collision.relativeVelocity.magnitude;
            if (speed > bound)
            {
                return false; // a speed Unity cannot be right about
            }
            ContactPoint[] points = collision.contacts;
            if (points == null || points.Length == 0 || IsExcluded(part) || KspHandles(part, points))
            {
                return false;
            }
            // Only the speed into the surface counts here, so that a part that merely scrapes along is left alone.
            float normalSpeed = Mathf.Abs(Vector3.Dot(collision.relativeVelocity, points[0].normal));
            if (normalSpeed <= part.crashTolerance)
            {
                return false;
            }
            Log.Info("damage: passed part=" + KspHelpers.PartName(part) + " speed=" + Fmt.F1(speed) + " normalSpeed=" + Fmt.F1(normalSpeed)
                + " tolerance=" + Fmt.F1((float)part.crashTolerance));
            part.HandleCollision(collision);
            return true;
        }

        /// <summary>
        /// Whether the contact counts in KSP's own damage rule: the main collider of the part, or of a small part fixed to it,
        /// is among those that touch.
        /// </summary>
        internal static bool KspHandles(Part part, ContactPoint[] points)
        {
            if (Involves(part.collider, points))
            {
                return true;
            }
            for (int i = 0; part.children != null && i < part.children.Count; i++)
            {
                Part child = part.children[i];
                if (child != null && child.physicalSignificance != Part.PhysicalSignificance.FULL && Involves(child.collider, points))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>A wheel or a landing leg.</summary>
        internal static bool IsWheel(Part part)
        {
            return part.FindModuleImplementing<ModuleWheelBase>() != null;
        }

        /// <summary>The collider takes part in one of the contact points.</summary>
        private static bool Involves(Collider collider, ContactPoint[] points)
        {
            for (int i = 0; collider != null && points != null && i < points.Length; i++)
            {
                if (points[i].thisCollider == collider || points[i].otherCollider == collider)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Parts that are never passed on: wheels and legs (their suspension colliders report speeds that mean nothing), kerbals,
        /// fairings, asteroids and comets, which KSP treats in ways of its own.
        /// </summary>
        private static bool IsExcluded(Part part)
        {
            return IsWheel(part)
                || part.FindModuleImplementing<KerbalEVA>() != null
                || part.FindModuleImplementing<ModuleProceduralFairing>() != null
                || part.FindModuleImplementing<ModuleAsteroid>() != null
                || part.FindModuleImplementing<ModuleComet>() != null;
        }
    }
}
