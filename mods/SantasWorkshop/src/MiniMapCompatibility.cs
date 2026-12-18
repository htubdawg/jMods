using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>Keeps the optional HalfGripMiniMap renderer from closing the Workshop stage.</summary>
	internal static class MiniMapCompatibility
	{
		internal static void Install(Harmony harmony)
		{
			try
			{
				// HalfGripMiniMap/MiniMap/src/TrackImage.cs at 0a9b85d52a1b28ffaafd5c4bca54125470f4b744.
				Type image = AccessTools.TypeByName("HalfGripMiniMap.TrackImage");
				Type palette = AccessTools.TypeByName("HalfGripMiniMap.Palette");
				if (image == null || palette == null)
				{
					return;
				}
				MethodInfo build = AccessTools.DeclaredMethod(image, "Build",
					new[] { typeof(List<Vector3>), palette, typeof(int), typeof(int), typeof(int) });
				MethodInfo transpiler = AccessTools.DeclaredMethod(typeof(MiniMapCompatibility), nameof(OpenRoad));
				if (build == null || Harmony.GetPatchInfo(build)?.Transpilers.Any(patch => patch.PatchMethod == transpiler) == true)
				{
					return;
				}
				harmony.Patch(build, transpiler: new HarmonyMethod(transpiler));
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("Could not enable the open Workshop route in MiniMap: " + e.Message);
			}
		}

		private static IEnumerable<CodeInstruction> OpenRoad(IEnumerable<CodeInstruction> instructions)
		{
			List<CodeInstruction> code = instructions.ToList();
			int wrap = code.FindIndex(instruction => instruction.opcode == OpCodes.Rem);
			if (wrap < 0 || code.FindLastIndex(instruction => instruction.opcode == OpCodes.Rem) != wrap ||
				wrap + 1 >= code.Count || code[wrap + 1].opcode != OpCodes.Ldelem || !Equals(code[wrap + 1].operand, typeof(Vector2)))
			{
				Mod.Log.LogWarning("MiniMap's route renderer no longer has the expected road index. The Workshop map may show a closing line.");
				return code;
			}

			// Replace px[(i + 1) % n] with an index that can leave the final road segment at its endpoint.
			// Drawing a zero-length segment preserves the rounded end cap in the stock renderer.
			code[wrap].opcode = OpCodes.Ldarg_0;
			code[wrap].operand = null;
			code.Insert(wrap + 1, new CodeInstruction(OpCodes.Call,
				AccessTools.DeclaredMethod(typeof(MiniMapCompatibility), nameof(NextPoint))));
			return code;
		}

		private static int NextPoint(int next, int count, List<Vector3> points) =>
			next == count && Track.IsOpenLine(points) ? count - 1 : next % count;
	}
}
