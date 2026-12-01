using BepInEx.Configuration;
using BepInEx.Logging;
using HalfGripTools;
using UnityEngine;

namespace HalfGripOpenWorld
{
	/// <summary>
	/// A free-roam map, Open World: a square of generated land 32,000 units (about 9.7 km) across with towns, villages and roads, streamed in tiles around the car. Like
	/// the Highway mod it has no scene of its own. It is built from code inside the Tokyo scene when an Open World race loads.
	///
	/// Two things make the size work. A floating origin (<see cref="Origin"/>) moves the whole scene back near 0,0 whenever the car gets
	/// far from it, so the physics never runs where float precision is coarse. And the terrain is a pure function of world coordinates
	/// (<see cref="WorldGen"/>), so any tile can be built at any time, in any order, the same on every machine.
	///
	/// Only settings that are local to one player are settings (how far tiles load, when the origin shifts, the debug tools). The world
	/// itself is not: every player in a room has to drive on the same ground.
	/// </summary>
	public class Mod : HalfGripMod
	{
		internal static ManualLogSource Log;
		internal static ModContext Ctx;

		internal static ConfigEntry<bool> TestMode;
		internal static ConfigEntry<float> RespawnSeconds;
		internal static ConfigEntry<int> TileRadius;
		internal static ConfigEntry<float> ShiftDistance;
		internal static ConfigEntry<int> GrassReach;
		internal static ConfigEntry<int> TreeShadowReach;
		internal static ConfigEntry<bool> ShowFarView;
		internal static ConfigEntry<float> FarReach;
		internal static ConfigEntry<bool> FarSkyline;
		internal static ConfigEntry<bool> ShowDeer;
		internal static ConfigEntry<float> DeerAmount;
		internal static ConfigEntry<bool> ShowTraffic;
		internal static ConfigEntry<int> TrafficPhysics;
		internal static ConfigEntry<int> TrafficLoose;
		internal static ModKey FollowCarKey;
		internal static ModKey ShowTruckKey;
		internal static ConfigEntry<bool> TrafficMap;
		internal static ConfigEntry<bool> Teleport;
		internal static ModKey TeleportKey;
		internal static ConfigEntry<bool> ShowCoords;
		internal static ConfigEntry<bool> WeatherSkip;
		internal static ModKey WeatherSkipKey;
		internal static ModKey WeatherFastKey;
		internal static ConfigEntry<bool> Verbose;

		/// <summary>The map entry the mod adds to the run config, once it exists.</summary>
		internal static MapDefinition Map;

		/// <summary>A detail line for the log: only written when Debug.VerboseLog is on.</summary>
		internal static void Info(string text)
		{
			if (Verbose != null && Verbose.Value)
			{
				Log.LogInfo(text);
			}
		}

		public override void Load(ModContext ctx)
		{
			Log = ctx.Log;
			Ctx = ctx;

			TestMode = ctx.Config.Bind("Map", "TestMode", false, "Every race you start is in the Open World, whatever the run map says. For trying it out. Off, the Open World is only reached from a Multiplayer room's map list (it is never dealt on a run map: a free-roam race has no finish).");
			RespawnSeconds = ctx.Config.Bind("Map", "RespawnSeconds", 3f, new ConfigDescription("Solo: how many seconds after a wreck the car is put back on the nearest road, repaired. (In a Multiplayer room the room's own respawn time counts.)", new AcceptableValueRange<float>(1f, 30f)));
			TileRadius = ctx.Config.Bind("World", "TileRadius", 5, new ConfigDescription("How many tiles of ground (250 units, about 75 m, a side) are kept loaded around the car in each direction. 5 is about 420 m, which the fog hides. More draws further and costs memory and frame time. Only changes your own view.", new AcceptableValueRange<int>(2, 10)));
			GrassReach = ctx.Config.Bind("World", "GrassReach", 2, new ConfigDescription("Grass is drawn on the tiles this many tiles round the car's (2 is about 190 m). 0 turns grass off. Only changes your own view (grass has no collision).", new AcceptableValueRange<int>(0, 4)));
			TreeShadowReach = ctx.Config.Bind("World", "TreeShadowReach", 2, new ConfigDescription("Trees cast shadows on the tiles this many tiles round the car's (2 is about 190 m); further off they are drawn without. Less costs less frame time in the woods. Only changes your own view.", new AcceptableValueRange<int>(0, 10)));
			ShowFarView = ctx.Config.Bind("World", "FarView", true, "Draw the whole world at low detail past the loaded tiles (mountains, coast, woods and towns to the horizon), and see as far as the weather lets you: far on a clear day, close in the rain. Off, the fog ends where the loaded tiles end, as before 0.19.0. Only changes your own view.");
			FarReach = ctx.Config.Bind("World", "FarViewDistance", 14000f, new ConfigDescription("With FarView on, how far the low-detail world is drawn, in game units (the world is 32000 across). Past it, FarSkyline paints the land into the sky; with FarSkyline off, this is the furthest you can see on the clearest day. Less costs less frame time. Only changes your own view.", new AcceptableValueRange<float>(4000f, 20000f)));
			FarSkyline = ctx.Config.Bind("World", "FarSkyline", true, "With FarView on, paint the land past FarViewDistance into the sky, so on a clear day you see across the whole world (mountains 9 km off as hazy shapes on the horizon) and the fog no longer closes at the far view's edge. Off, it does, as before 0.20.0. Only changes your own view.");
			ShowDeer = ctx.Config.Bind("World", "Deer", true, "Draw the white-tailed deer: small groups on the edges of woods and fields by the country lanes, grazing on the verges and now and then crossing the road one at a time, most out at dawn and dusk. Where they are is drawn from the race's seed, so in a room everybody has them in the same places. They notice a car coming and bolt, into cover or over the road in front of it; a shot or one of them killed sends them off too. Hitting one damages the car (more the faster) and kills it, and a deer can be shot. In a room everybody sees the same deer do the same thing, and a deer killed by anybody lies dead for everybody. Off, you see none and cannot hit or startle any.");
			DeerAmount = ctx.Config.Bind("World", "DeerAmount", 1f, new ConfigDescription("How many deer groups there are, for trying out what feels right: 1 is the standard (160 groups, about 540 deer, over the whole country), 0.5 half, 0 none; above 1 there are only so many places deer can live, so 2 gives about a third more (about 215 groups) and 4 about half more (about 245). Only alone: in a Multiplayer room it is always 1, so everybody has the same deer. Takes effect at the next race.", new AcceptableValueRange<float>(0f, 4f)));
			ShowTraffic = ctx.Config.Bind("World", "Traffic", true, "Draw the traffic: the households' cars driving to work, the shops and friends and back on plans worked out from the race's seed, and the cars passing through on the highway, every one simulated all race long wherever it is, so a queue you leave behind is still there when you come back. Parked on their drives, at the kerb and in the car parks between trips. Busiest at the evening rush, quiet at night. Off, you see none (they are still simulated).");
			TrafficPhysics = ctx.Config.Bind("World", "TrafficPhysics", 60, new ConfigDescription("With Traffic on, at most how many of the traffic cars near you (within 300 units, about 90 m) are real cars with physics: the same cars driving their day, but they can be pushed, shot and wrecked. One knocked off the road finds its way back to its lane and drives on; one wrecked, left on its side or stuck is gone from its day for the rest of the race; the others drive on as before once you are 400 units (about 120 m) away. The default is enough for every moving car near you to be one. 0: none, every traffic car is drawn (one you are about to hit is made real for the moment: see TrafficLoose). More costs more frame time. Only changes your own game.", new AcceptableValueRange<int>(0, 120)));
			TrafficLoose = ctx.Config.Bind("World", "TrafficLoose", 6, new ConfigDescription("With Traffic on, at most how many traffic cars you are about to hit become real cars at that moment when they would otherwise be like walls: parked cars (on their brakes: a nudge barely moves one, a hard hit shoves and spins it), cars pulling out of their space or into it, and moving cars that are not physics cars just then (they brake to a stop). One you leave untouched goes back to how it was once you are 60 units (about 18 m) away. One you knock carries on its day: a moving one drives on at once, a parked one sets off from where it ended up when its trip is due (if you are near; else once you are out of sight of it, from its space); one wrecked or left on its side is gone from its day. Separate from TrafficPhysics, so it takes nothing from the cars driving near you. 0: none, parked cars are walls. Only changes your own game.", new AcceptableValueRange<int>(0, 20)));
			ShiftDistance = ctx.Config.Bind("World", "ShiftDistance", 1000f, new ConfigDescription("When the car is this many game units (1000 is about 300 m) from the scene's origin, the whole scene is moved back so the car is near 0,0 again. Smaller keeps the physics more precise and shifts more often. Only changes your own game.", new AcceptableValueRange<float>(250f, 4000f)));
			Teleport = ctx.Config.Bind("Debug", "Teleport", false, "Let the Teleport key (Settings > Controls, F7 unless rebound) jump the car to the next of the world's key places (the spawn, the towns, the retail park, the villages, a filling station, the mountain pass, the circuits), and Shift with it to the one before, to test far parts of the world. Works in a Multiplayer room too, so it is off by default.");
			ShowCoords = ctx.Config.Bind("Debug", "ShowCoords", false, "Show the car's world position, the origin offset, the tile count, the sky (the time, the rain, cloud and wetness at the car, the grip, the nearest storm) and the traffic (cars driving and parked, what it costs) in the top left corner. With it on, the Follow traffic car key (Settings > Controls, F11 unless rebound) picks the moving car nearest you (again: the next nearest; Shift: none) and shows its day and where it is however far it goes; the Show truck key (Insert unless rebound) parks the tractor trailer broadside ahead of you, to look at.");
			TrafficMap = ctx.Config.Bind("Debug", "TrafficMap", false, "With ShowCoords on, show every traffic car in the world on a map in the top right corner, as the simulation has it however far off: moving cars green, cars standing in a queue or held at a junction red, those simulated in detail round you white (pink standing), you a yellow cross.");
			WeatherSkip = ctx.Config.Bind("Debug", "WeatherSkip", false, "Let the Weather skip key (Settings > Controls, F5 unless rebound) move your own sky 5 minutes on (Shift: back), and the Weather fast key (F2 unless rebound) turn on and off a 10x speed for it: the time of day (an hour is 100 seconds) and the storms, to test them; the traffic follows it forward (not back). Only your own view: in a Multiplayer room your sky is then out of step with the others' until the next race.");
			Verbose = ctx.Config.Bind("Debug", "VerboseLog", false, "Write the detailed log (each origin shift, tile timings) to the BepInEx log. Off, only the world's build, warnings and errors are logged.");

			MapEntry.Ensure();
			// The layout (towns, villages, roads) is pure arithmetic and takes a few hundred milliseconds: worked out in the background
			// now, so the first Open World race does not wait for it.
			System.Threading.Tasks.Task.Run(() =>
			{
				try
				{
					Network.Ensure();
				}
				catch (System.Exception e)
				{
					Log.LogError("The world layout could not be built: " + e);
					return;
				}
				try
				{
					// The far view's low-detail world, from the layout: a second or two more.
					FarGrid.Ensure();
				}
				catch (System.Exception e)
				{
					Log.LogError("The far view's world could not be built (the far view stays off): " + e);
				}
				try
				{
					// Where deer could live, from the layout, so the first race only draws its groups.
					DeerSites.Ensure();
				}
				catch (System.Exception e)
				{
					Log.LogError("The deer's places could not be found (no deer): " + e);
				}
			});
			ctx.OnSceneLoaded(scene =>
			{
				MapEntry.Ensure();
				// The Forest's pines are only loaded with the main menu (and the Forest map): picked up and kept the first time they are.
				Trees.Capture();
				MultiplayerLink.Hook(ctx);
				WorldScene.OnSceneLoaded(scene);
			});
			// The events' lobbies in a room go over HalfGripTools' channel between this mod's copies (EventRoom, EventLink).
			EventLink.Hook(ctx);
			// In the game's own Controls list (shown while their debug setting is on), so they can be rebound there and never take a key
			// the game or another mod has: the game's are F1, F3, F4, F6, F8 (its bug report), F9, F10 and F12.
			TeleportKey = ctx.Keys.Add(KeyCode.F7, "Teleport (Open World)", Controls.Section.Race, () => Teleport.Value);
			WeatherSkipKey = ctx.Keys.Add(KeyCode.F5, "Weather skip (Open World)", Controls.Section.Race, () => WeatherSkip.Value);
			WeatherFastKey = ctx.Keys.Add(KeyCode.F2, "Weather fast (Open World)", Controls.Section.Race, () => WeatherSkip.Value);
			FollowCarKey = ctx.Keys.Add(KeyCode.F11, "Follow traffic car (Open World)", Controls.Section.Race, () => ShowCoords.Value);
			if (FollowCarKey == null)
			{
				Log.LogWarning("The Follow traffic car key's default (F11) is taken: rebind it in Settings > Controls");
			}
			ShowTruckKey = ctx.Keys.Add(KeyCode.Insert, "Show truck (Open World)", Controls.Section.Race, () => ShowCoords.Value);
			if (ShowTruckKey == null)
			{
				Log.LogWarning("The Show truck key's default (Insert) is taken: rebind it in Settings > Controls");
			}
			ctx.OnUnload(MapEntry.Remove);
			ctx.PatchAll();
		}

		public override void Unload()
		{
			WorldScene.Unload();
		}
	}
}
