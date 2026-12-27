using System;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// Tells the controller when a part hits something. Unity sends OnCollisionEnter to every component on the GameObject that
    /// has the Rigidbody, so a component added next to KSP's own Part component receives the same messages as the part itself.
    /// This class only passes the contact on; the rules are in <see cref="SlowMoController.OnContact"/>.
    /// </summary>
    internal sealed class ContactSensor : MonoBehaviour
    {
        /// <summary>The part this sensor sits on; looked up at the first contact.</summary>
        private Part part;

        /// <summary>Puts a sensor on the part when it has none yet. Returns true when one was added.</summary>
        internal static bool AddTo(Part part)
        {
            if (part == null || part.gameObject == null || part.gameObject.GetComponent<ContactSensor>() != null)
            {
                return false;
            }
            part.gameObject.AddComponent<ContactSensor>();
            return true;
        }

        /// <summary>Called by Unity when one of the part's colliders starts to touch another collider.</summary>
        private void OnCollisionEnter(Collision collision)
        {
            try
            {
                if (part == null)
                {
                    part = GetComponent<Part>();
                }
                SlowMoController controller = SlowMoController.Instance;
                if (part != null && controller != null)
                {
                    controller.OnContact(part, collision);
                }
            }
            catch (Exception e)
            {
                Log.Error("ContactSensor.OnCollisionEnter", e);
            }
        }
    }
}
