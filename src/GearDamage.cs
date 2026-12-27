using System;
using System.Collections.Generic;
using System.Reflection;

namespace SlowMoImpacts
{
    /// <summary>
    /// Landing gear and wheels break differently from other parts: the part stays on the craft, and KSP's module
    /// ModuleWheelDamage marks it as damaged. This class reads that module.
    ///
    /// The static half answers questions about one part or module. An instance (one per flight scene, owned by the controller)
    /// watches the active craft and says which gear broke since the last physics step.
    ///
    /// The two fields are read by name (reflection), so the plugin needs no compile-time reference to KSP's wheel modules. If a
    /// KSP version lacks a field, only the gear features stop working.
    /// </summary>
    internal sealed class GearDamage
    {
        /// <summary>Name of KSP's module, as PartModule.moduleName gives it.</summary>
        private const string ModuleName = "ModuleWheelDamage";

        /// <summary>Which class the two fields below were looked up in. A mod may derive its own class from KSP's.</summary>
        private static Type fieldsOf;

        /// <summary>ModuleWheelDamage.isDamaged (bool), or null when not found.</summary>
        private static FieldInfo damagedField;

        /// <summary>ModuleWheelDamage.impactDamageVelocity (float, m/s), or null when not found.</summary>
        private static FieldInfo impactVelocityField;

        /// <summary>The "field not found" line is written once per game run.</summary>
        private static bool missingLogged;

        /// <summary>The craft being watched.</summary>
        private Vessel craft;

        /// <summary>
        /// Its part count when <see cref="modules"/> was filled; another count means the list is out of date.
        /// </summary>
        private int partCount;

        /// <summary>The wheel damage modules on the craft now.</summary>
        private readonly List<PartModule> modules = new List<PartModule>();

        /// <summary>
        /// Whether each module was damaged when it was last looked at. This survives a change of the part count on purpose: in a
        /// crash a gear often breaks in the same physics step in which another part is lost, and it must still count as newly
        /// broken.
        /// </summary>
        private readonly Dictionary<PartModule, bool> wasDamaged = new Dictionary<PartModule, bool>();

        /// <summary>The result of <see cref="NewlyBroken"/>, reused so no list is created on every physics step.</summary>
        private readonly List<Part> broken = new List<Part>();

        /// <summary>
        /// The parts whose gear broke since the last call. Gear that is already damaged when it is seen for the first time does
        /// not count. The returned list is reused by the next call.
        /// </summary>
        internal List<Part> NewlyBroken(Vessel vessel)
        {
            broken.Clear();
            if (vessel != craft)
            {
                craft = vessel;
                partCount = -1;
                wasDamaged.Clear();
            }
            if (vessel.parts.Count != partCount)
            {
                partCount = vessel.parts.Count;
                FindModules(vessel);
            }
            for (int i = 0; i < modules.Count; i++)
            {
                PartModule module = modules[i];
                if (module == null)
                {
                    continue;
                }
                bool damaged = IsDamaged(module);
                bool before;
                if (wasDamaged.TryGetValue(module, out before) && damaged && !before)
                {
                    broken.Add(module.part);
                }
                wasDamaged[module] = damaged; // also notes a repair, so the same gear can break again
            }
            return broken;
        }

        /// <summary>Fills <see cref="modules"/> from the craft's parts.</summary>
        private void FindModules(Vessel vessel)
        {
            modules.Clear();
            for (int i = 0; i < vessel.parts.Count; i++)
            {
                PartModule module = Find(vessel.parts[i]);
                if (module != null)
                {
                    modules.Add(module);
                }
            }
        }

        /// <summary>
        /// The speed in m/s at which the part's gear gets damaged by an impact, or 0 when the part has no such limit (KSP's
        /// default) or is no wheel or gear.
        /// </summary>
        internal static float ImpactVelocity(Part part)
        {
            PartModule module = Find(part);
            if (module == null)
            {
                return 0f;
            }
            LookUpFields(module.GetType());
            return impactVelocityField != null ? (float)impactVelocityField.GetValue(module) : 0f;
        }

        /// <summary>Whether KSP has marked this gear as damaged.</summary>
        private static bool IsDamaged(PartModule module)
        {
            LookUpFields(module.GetType());
            return damagedField != null && (bool)damagedField.GetValue(module);
        }

        /// <summary>The part's wheel damage module, or null.</summary>
        private static PartModule Find(Part part)
        {
            if (part == null || part.Modules == null)
            {
                return null;
            }
            for (int i = 0; i < part.Modules.Count; i++)
            {
                PartModule module = part.Modules[i];
                if (module != null && module.moduleName == ModuleName)
                {
                    return module;
                }
            }
            return null;
        }

        /// <summary>
        /// Finds the two fields in the module's class. Does nothing when that class was the last one looked at.
        /// </summary>
        private static void LookUpFields(Type type)
        {
            if (type == fieldsOf)
            {
                return;
            }
            fieldsOf = type;
            damagedField = Field(type, "isDamaged", typeof(bool));
            impactVelocityField = Field(type, "impactDamageVelocity", typeof(float));
            if (damagedField == null && !missingLogged)
            {
                missingLogged = true;
                Log.Info("gear: field isDamaged not found in " + type.Name);
            }
        }

        /// <summary>The field with this name and type, or null.</summary>
        private static FieldInfo Field(Type type, string name, Type fieldType)
        {
            FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return field != null && field.FieldType == fieldType ? field : null;
        }
    }
}
