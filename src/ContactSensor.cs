using System;
using UnityEngine;

namespace SlowMoImpacts
{
    // Added to the GameObject of every part of the active vessel (spec S2.3). Part's own GameObject carries the
    // Rigidbody and Part itself receives OnCollisionEnter there (interop finding Q3), so this component gets the
    // same Unity message. It only forwards the contact; every rule is in SlowMoController.OnContact.
    internal sealed class ContactSensor : MonoBehaviour
    {
        private Part part;

        private void OnCollisionEnter(Collision collision)
        {
            try
            {
                if (part == null)
                {
                    part = GetComponent<Part>();
                    if (part == null)
                    {
                        return;
                    }
                }
                SlowMoController controller = SlowMoController.Instance;
                if (controller != null)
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
