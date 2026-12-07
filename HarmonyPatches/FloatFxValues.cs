using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Object = UnityEngine.Object;

namespace ImBlindedByTheLights.HarmonyPatches {
	// There is no way of asking the targets what their current value is, which we need to be able to put it back
	static class FloatFxValues {
		static readonly Dictionary<(FloatFxGroupEffectTarget target, int groupId, int elementId), float> values =
			new Dictionary<(FloatFxGroupEffectTarget target, int groupId, int elementId), float>();

		public static void Set(FloatFxGroupEffectTarget target, int groupId, int elementId, float value) => values[(target, groupId, elementId)] = value;

		public static void Set((FloatFxGroupEffectTarget target, int groupId, int elementId) key, float value) => values[key] = value;

		// Everything starts out at 0, see the constructor of FloatFxGroupEffect
		public static float Get((FloatFxGroupEffectTarget target, int groupId, int elementId) key) => values.TryGetValue(key, out var value) ? value : 0f;

		public static (FloatFxGroupEffectTarget target, int groupId, int elementId)[] FindAll() {
			return Object.FindObjectsOfType<FloatFxGroupEffectManager>(true)
				.Where(x => x._floatFxGroupEffects != null)
				.SelectMany(x => x._floatFxGroupEffects).SelectMany(x => FloatFxSetters.GetKeys(x._handler?._setValue?.Target))
				.Concat(Object.FindObjectsOfType<TriggerFloatFxGroupEffectManager>(true)
					.SelectMany(x => x._floatFxGroupEffects).Select(x => (x._initData.target, x._initData.groupId, x._initData.elementId)))
				.Concat(Object.FindObjectsOfType<CompositeLightController>(true)
					.Where(x => x._floatFxHandlersBySet != null)
					.SelectMany(x => x._floatFxHandlersBySet).SelectMany(x => x.Values).SelectMany(x => FloatFxSetters.GetKeys(x._setValue?.Target)))
				.Where(x => x.target != null).Distinct().ToArray();
		}

		public static void Clear() => values.Clear();
	}

	/*
	 * FloatFxGroupEffect and CompositeLightController hand a lambda to their FloatFxEventHandler, which is what ends up
	 * calling SetValue on the targets (Both for the events and the tweens between them). The lambdas closure holds the IDs
	 */
	static class FloatFxSetters {
		// FloatFxGroupEffect: initData
		static readonly Type groupEffectClosure = FindClosure(typeof(FloatFxGroupEffect), "initData");
		static readonly AccessTools.FieldRef<object, FloatFxGroupEffect.InitData> groupEffectInitData =
			groupEffectClosure == null ? null : AccessTools.FieldRefAccess<FloatFxGroupEffect.InitData>(groupEffectClosure, "initData");

		// CompositeLightController: bucketTargets, elementId and the outer closure which has the groupId
		static readonly Type compositeClosure = FindClosure(typeof(CompositeLightController), "bucketTargets");
		static readonly AccessTools.FieldRef<object, FloatFxGroupEffectTarget[]> compositeTargets =
			compositeClosure == null ? null : AccessTools.FieldRefAccess<FloatFxGroupEffectTarget[]>(compositeClosure, "bucketTargets");
		static readonly AccessTools.FieldRef<object, int> compositeElementId =
			compositeClosure == null ? null : AccessTools.FieldRefAccess<int>(compositeClosure, "elementId");
		static readonly FieldInfo compositeOuterClosure =
			compositeClosure?.GetFields(AccessTools.all).FirstOrDefault(x => HasField(x.FieldType, "groupId"));
		static readonly AccessTools.FieldRef<object, object> compositeOuter =
			compositeOuterClosure == null ? null : AccessTools.FieldRefAccess<object>(compositeClosure, compositeOuterClosure.Name);
		static readonly AccessTools.FieldRef<object, int> compositeGroupId =
			compositeOuterClosure == null ? null : AccessTools.FieldRefAccess<int>(compositeOuterClosure.FieldType, "groupId");

		static Type FindClosure(Type owner, string field) =>
			owner.GetNestedTypes(AccessTools.all).FirstOrDefault(x => HasField(x, field) && GetSetter(x) != null);

		// AccessTools.DeclaredField logs a warning for every type that doesnt have the field
		static bool HasField(Type type, string field) => type.GetField(field, AccessTools.allDeclared) != null;

		static MethodInfo GetSetter(Type closure) => closure.GetMethods(AccessTools.all).FirstOrDefault(m => {
			var p = m.GetParameters();
			return m.DeclaringType == closure && m.ReturnType == typeof(void) && p.Length == 1 && p[0].ParameterType == typeof(float);
		});

		public static IEnumerable<MethodBase> GetSetters() {
			if(groupEffectInitData != null)
				yield return GetSetter(groupEffectClosure);

			if(compositeGroupId != null)
				yield return GetSetter(compositeClosure);
		}

		public static IEnumerable<(FloatFxGroupEffectTarget target, int groupId, int elementId)> GetKeys(object closure) {
			if(closure == null)
				yield break;

			if(groupEffectInitData != null && closure.GetType() == groupEffectClosure) {
				var initData = groupEffectInitData(closure);
				yield return (initData.target, initData.groupId, initData.elementId);
			} else if(compositeGroupId != null && closure.GetType() == compositeClosure) {
				var targets = compositeTargets(closure);
				if(targets == null)
					yield break;

				var groupId = compositeGroupId(compositeOuter(closure));
				var elementId = compositeElementId(closure);

				foreach(var target in targets)
					yield return (target, groupId, elementId);
			}
		}

		// Called for every value change (Including tweens), so this avoids going through GetKeys
		public static void Track(object closure, float value) {
			if(closure.GetType() == groupEffectClosure) {
				var initData = groupEffectInitData(closure);
				FloatFxValues.Set(initData.target, initData.groupId, initData.elementId, value);
			} else {
				var targets = compositeTargets(closure);
				if(targets == null)
					return;

				var groupId = compositeGroupId(compositeOuter(closure));
				var elementId = compositeElementId(closure);

				for(var i = 0; i < targets.Length; i++)
					FloatFxValues.Set(targets[i], groupId, elementId, value);
			}
		}
	}

	[HarmonyPatch]
	static class TrackFloatFxValues {
		static bool Prepare() {
			if(FloatFxSetters.GetSetters().Count() == 2)
				return true;

			Plugin.Log.Warn("Couldn't find all of the FloatFx setters, some effects might not be restored correctly");
			return FloatFxSetters.GetSetters().Any();
		}

		static IEnumerable<MethodBase> TargetMethods() => FloatFxSetters.GetSetters();

		static void Prefix(object __instance, float __0) => FloatFxSetters.Track(__instance, __0);
	}

	[HarmonyPatch(typeof(TriggerFloatFxGroupEffect), nameof(TriggerFloatFxGroupEffect.HandleFloatFxBeatmapEventCallback))]
	static class TrackTriggerFloatFxValues {
		static void Prefix(TriggerFloatFxGroupEffect.InitData ____initData, FloatFxBeatmapEventData currentEvent) =>
			FloatFxValues.Set(____initData.target, ____initData.groupId, ____initData.elementId, currentEvent.value);
	}
}
