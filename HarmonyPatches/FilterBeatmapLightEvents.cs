using HarmonyLib;
using System.Linq;
using System;
using System.Collections.Generic;

namespace ImBlindedByTheLights.HarmonyPatches {
	// The game keeps the last map for when its played again, the events need to be filtered again if the settings changed
	[HarmonyPatch(typeof(BeatmapDataLoader), nameof(BeatmapDataLoader.CreateOrGetTransformedBeatmapDataAsync))]
	static class ReloadMapWhenFilterChanged {
		static (bool, bool, bool, bool, bool, bool)? last = null;

		static void Prefix(BeatmapDataLoader __instance) {
			var c = Config.Instance;
			var now = (c.enablePlugin, c.disableBackLasers, c.disableCenterLights, c.disableRingLights, c.disableRotatingLasers, c.staticWhenNoLights);

			if(last != null && last != now)
				__instance.ClearLastUsedBeatmapCache();

			last = now;
		}
	}

	[HarmonyPatch(typeof(BeatmapDataTransformHelper), nameof(BeatmapDataTransformHelper.CreateTransformedBeatmapData))]
	static class FilterBeatmapLightEvents {
		public static bool endedUpWithAnyLights { get; private set; } = false;

		static void Postfix(ref IReadonlyBeatmapData __result) {
			if(!Config.Instance.enablePlugin)
				return;

			if(Config.Instance.disableBackLasers || Config.Instance.disableCenterLights || Config.Instance.disableRingLights || Config.Instance.disableRotatingLasers) {
				__result = __result.GetFilteredCopy(x => {
					if(!(x is BasicBeatmapEventData bbed))
						return x;

					switch(bbed.basicBeatmapEventType) {
						case BasicBeatmapEventType.Event0:
							if(Config.Instance.disableBackLasers) return null;
							break;
						case BasicBeatmapEventType.Event1:
							if(Config.Instance.disableBackLasers) return null;
							break;
						case BasicBeatmapEventType.Event2:
						case BasicBeatmapEventType.Event3:
						case BasicBeatmapEventType.Event12:
						case BasicBeatmapEventType.Event13:
							if(Config.Instance.disableRotatingLasers) return null;
							break;
						case BasicBeatmapEventType.Event4:
							if(Config.Instance.disableCenterLights) return null;
							break;
					}
					return x;
				});
			}

			endedUpWithAnyLights = false;

			if(Config.Instance.staticWhenNoLights) {
				foreach(var x in __result.allBeatmapDataItems) {
					// Event boxes - V3 maps can have these, for V4 maps its the common case
					if(x is LightColorBeatmapEventData lcbed) {
						if(lcbed.brightness > 0 || (lcbed.strobeBeatFrequency > 0 && lcbed.strobeBrightness > 0)) {
							endedUpWithAnyLights = true;
							break;
						}
						continue;
					}

					if(!(x is BasicBeatmapEventData bbed))
						continue;

					var lType = (int)bbed.basicBeatmapEventType;

					if(lType >= 0 && lType < 8 && (bbed.value > 0 || bbed.floatValue > 0)) {
						endedUpWithAnyLights = true;
						break;
					}
				}
			}
		}
	}
}
