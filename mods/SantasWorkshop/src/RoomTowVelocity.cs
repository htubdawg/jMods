using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// While the reindeer carry a car, its body is kinematic and moved by the tow, so the velocity the Multiplayer mod reads from it
	/// isn't the tow's. The other machines' stand-ins extrapolate from that velocity between updates (its <c>RemoteCar.FixedUpdate</c>),
	/// so without the real one a towed car lurches from update to update and its reindeer with it. The mod's senders are rewritten to
	/// ask <see cref="WorkshopRescue.SentVelocity"/> instead, which gives the tow's velocity for a towed car and the body's otherwise.
	/// </summary>
	internal static class RoomTowVelocity
	{
		private static bool installed;

		internal static void Install(Harmony harmony)
		{
			if (installed)
			{
				return;
			}
			try
			{
				// 4l3x4nd3r0/HalfGripMods mods/Multiplayer/src/RaceSync.cs at 47d3bab: SendState sends this machine's car and SendAi
				// (the host) its AI cars, each with rb.linearVelocity, 20 times a second.
				Type sync = AccessTools.TypeByName("Multiplayer.RaceSync");
				if (sync == null)
				{
					return;
				}
				installed = true;
				MethodInfo transpiler = AccessTools.DeclaredMethod(typeof(RoomTowVelocity), nameof(SendTowVelocity));
				foreach (string name in new[] { "SendState", "SendAi" })
				{
					MethodInfo sender = AccessTools.DeclaredMethod(sync, name, Type.EmptyTypes);
					if (sender == null)
					{
						Mod.Log.LogWarning($"The Multiplayer mod no longer has RaceSync.{name}: towed cars may look jerky to other players.");
						continue;
					}
					harmony.Patch(sender, transpiler: new HarmonyMethod(transpiler));
				}
			}
			catch (Exception e)
			{
				Mod.Log.LogWarning("Could not send the reindeer tow's velocity to the room: " + e.Message);
			}
		}

		private static IEnumerable<CodeInstruction> SendTowVelocity(IEnumerable<CodeInstruction> instructions, MethodBase original)
		{
			MethodInfo read = AccessTools.PropertyGetter(typeof(Rigidbody), nameof(Rigidbody.linearVelocity));
			MethodInfo tow = AccessTools.DeclaredMethod(typeof(WorkshopRescue), nameof(WorkshopRescue.SentVelocity));
			int replaced = 0;
			foreach (CodeInstruction instruction in instructions)
			{
				// Same stack either way: the body in, its velocity out.
				if (read != null && tow != null && instruction.Calls(read))
				{
					replaced++;
					yield return new CodeInstruction(OpCodes.Call, tow).MoveLabelsFrom(instruction).MoveBlocksFrom(instruction);
					continue;
				}
				yield return instruction;
			}
			if (replaced == 0)
			{
				Mod.Log.LogWarning($"RaceSync.{original?.Name} no longer reads a car's velocity: towed cars may look jerky to other players.");
			}
			else
			{
				Mod.Info($"Workshop room: RaceSync.{original?.Name} sends the reindeer tow's velocity ({replaced} read(s)).");
			}
		}
	}
}
