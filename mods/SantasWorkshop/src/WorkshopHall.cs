using System;
using System.Collections.Generic;

namespace HalfGripSantasWorkshop
{
	/// <summary>
	/// The Toy Works hall's shell (owner, 2026-12-04: the old building "looks horrible"; rework asked 2026-12-05): a timber barn with a
	/// snowy gable roof on exposed trusses, red board walls over a green wainscot, moonlit windows, posts hung with wreaths, pine
	/// garlands with coloured bulbs along both sides of the aisle and bunting over it. Every piece is a box, in the hall's frame
	/// (x across with the road from -22 to 22, the factory floor beyond the partition at x 24.5; y up; z down the aisle from the
	/// entrance), in game units. No Unity types, so the route check can test the driving corridor and write the hall out for the
	/// preview (<c>tools/workshop/hall.mjs</c>). The conveyor, counter and the GLB dressing stay where they were.
	/// </summary>
	internal static class WorkshopHall
	{
		internal enum Paint
		{
			Timber, DarkTimber, RedBoard, Cream, Green, Gold, Snow, Rubber, Ribbon, Beam, Lamp, Window,
			BulbRed, BulbGreen, BulbGold, BulbBlue, Pine,
		}

		/// <summary>Flat palette colours and their glow (emission over colour), in <see cref="Paint"/> order.</summary>
		internal static readonly (int Rgb, float Glow)[] Colours =
		{
			(0x7A4A2A, 0.30f), (0x4A2C1A, 0.26f), (0xA3303A, 0.30f), (0xE8D9B5, 0.34f), (0x2F6B45, 0.30f), (0xD9A441, 0.50f),
			(0xDCE8F2, 0.42f), (0x283138, 0.25f), (0xF1C064, 0.48f), (0x8C3036, 0.26f), (0xFFD49A, 1.80f), (0x9CC4E8, 1.10f),
			(0xFF4A4A, 2.20f), (0x5CFF7A, 2.20f), (0xFFD050, 2.20f), (0x5AB8FF, 2.20f), (0x1F5A33, 0.30f),
		};

		/// <summary>
		/// One box: centre, size, and one turn, about x (<see cref="Pitch"/>, +z tips down) or about z (<see cref="Roll"/>, +x tips
		/// up), in degrees. Solid boxes get a collider.
		/// </summary>
		internal readonly struct Box
		{
			internal readonly string Name;
			internal readonly Paint Paint;
			internal readonly float X, Y, Z, W, H, D, Pitch, Roll;
			internal readonly bool Solid;

			internal Box(string name, Paint paint, float x, float y, float z, float w, float h, float d, bool solid = false, float pitch = 0f, float roll = 0f)
			{
				Name = name;
				Paint = paint;
				X = x;
				Y = y;
				Z = z;
				W = w;
				H = h;
				D = d;
				Solid = solid;
				Pitch = pitch;
				Roll = roll;
			}

			/// <summary>The eight corners in the hall's frame: bit 0 picks +x, bit 1 +y, bit 2 +z of the box's own axes.</summary>
			internal (float X, float Y, float Z)[] Corners()
			{
				var corners = new (float, float, float)[8];
				double pitch = Pitch * Math.PI / 180.0, roll = Roll * Math.PI / 180.0;
				float cp = (float)Math.Cos(pitch), sp = (float)Math.Sin(pitch), cr = (float)Math.Cos(roll), sr = (float)Math.Sin(roll);
				for (int i = 0; i < 8; i++)
				{
					float x = ((i & 1) != 0 ? 0.5f : -0.5f) * W, y = ((i & 2) != 0 ? 0.5f : -0.5f) * H, z = ((i & 4) != 0 ? 0.5f : -0.5f) * D;
					// About x: y' = y cos − z sin, z' = y sin + z cos (so +z goes down for a positive pitch). About z: +x goes up.
					float y1 = y * cp - z * sp, z1 = y * sp + z * cp;
					float x2 = x * cr - y1 * sr, y2 = x * sr + y1 * cr;
					corners[i] = (X + x2, Y + y2, Z + z1);
				}
				return corners;
			}
		}

		/// <summary>The hall's lights: position, range, intensity (warm white).</summary>
		internal static IReadOnlyList<(float X, float Y, float Z, float Range, float Intensity)> Lights()
		{
			var lights = new List<(float, float, float, float, float)>();
			foreach (float z in LampRows)
			{
				lights.Add((-0.3f, Roof - 2.2f, z, 30f, 3f));
				lights.Add((39f, 11.9f, z, 32f, 5f));
			}
			foreach (float z in TaskRows)
			{
				lights.Add((45f, 11.99f, z, 22f, 4.5f));
			}
			return lights;
		}

		/// <summary>Nothing over the road (x -22 to 22) comes lower than this: the trailer is 13.6 tall.</summary>
		internal const float Headroom = 14.2f;
		internal const float RoadEdge = 22f;
		/// <summary>The roof's ridge height and its line across the hall.</summary>
		internal const float Ridge = 24f, RidgeX = 17f;
		/// <summary>The partition's open windows onto the factory floor (z ranges), where the Yeti is seen.</summary>
		internal static readonly (float From, float To)[] Windows = { (58f, 140f), (149f, 222f), (231f, 269f) };

		private const float Entry = WorkshopStageLayout.Entrance, Exit = WorkshopStageLayout.Exit;
		private const float Partition = WorkshopStageLayout.Partition, Roof = WorkshopStageLayout.Roof;
		private const float OuterX = -25.7f, BackX = 59f, EaveLeft = -27f, EaveRight = 61f;
		private static readonly float[] LampRows = { Entry + 2f, 50f, 114f, 175f, 235f, 295f, Exit - 2f };
		private static readonly float[] TaskRows = { 90f, 163f, 244f };
		private static readonly float[] BuntingRows = { 82f, 145f, 205f, 265f };
		/// <summary>The GLB dressing's striped pilasters along the outer wall (z), signs in the bays starting at the 2nd, 4th, ...</summary>
		private static readonly float[] Pilasters = { -35f, 10f, 55f, 100f, 145f, 190f, 235f, 280f, 325f };

		internal static List<Box> Boxes()
		{
			var boxes = new List<Box>(800);
			float depth = Exit - Entry, center = (Exit + Entry) * 0.5f;
			Walls(boxes, depth, center);
			Partitions(boxes, depth, center);
			RoofAndTrusses(boxes, depth, center);
			Garlands(boxes);
			Bunting(boxes);
			Lamps(boxes);
			for (int i = 0; i < 9; i++)
			{
				boxes.Add(new Box("Entrance stripe", i % 2 == 0 ? Paint.Ribbon : Paint.Beam, -21.5f + i * 5.25f, 0.045f, Entry + 2.2f, 2.6f, 0.045f, 3.4f));
			}
			return boxes;
		}

		private static void Walls(List<Box> boxes, float depth, float center)
		{
			boxes.Add(new Box("Outer wall", Paint.RedBoard, OuterX, Roof * 0.5f, center, 2.4f, Roof, depth, true));
			boxes.Add(new Box("Outer wainscot", Paint.Green, -24.3f, 2.2f, center, 0.4f, 4.4f, depth));
			boxes.Add(new Box("Outer chair rail", Paint.Cream, -24.25f, 4.5f, center, 0.5f, 0.4f, depth));
			boxes.Add(new Box("Outer eave trim", Paint.Cream, -24.25f, Roof - 0.4f, center, 0.5f, 0.6f, depth));
			boxes.Add(new Box("Factory back wall", Paint.RedBoard, BackX, Roof * 0.5f, center, 2.4f, Roof, depth, true));
			boxes.Add(new Box("Back wainscot", Paint.Green, 57.6f, 2.2f, center, 0.4f, 4.4f, depth));
			boxes.Add(new Box("Factory side floor", Paint.Timber, 42f, 0.12f, center, 34f, 0.24f, depth, true));
			for (int k = 0; k < 11; k++)
			{
				boxes.Add(new Box("Floor seam", Paint.DarkTimber, 26f + 3.1f * k, 0.25f, center, 0.25f, 0.03f, depth));
			}

			// The GLB dressing (WorkshopDressingModels) stands striped pilasters on the outer wall every 45 units from z -35 with a sign in
			// every other bay: a moonlit window in each bay without a sign, a wreath on the wall above each pilaster.
			foreach (float z in Pilasters)
			{
				Wreath(boxes, -23.05f, 12.9f, z);
			}
			for (int bay = 0; bay + 1 < Pilasters.Length; bay += 2)
			{
				float mid = (Pilasters[bay] + Pilasters[bay + 1]) * 0.5f;
				boxes.Add(new Box("Outer window", Paint.Window, -24.38f, 9f, mid, 0.2f, 5f, 12f));
				boxes.Add(new Box("Window head", Paint.Cream, -24.2f, 11.75f, mid, 0.5f, 0.5f, 13f));
				boxes.Add(new Box("Window sill", Paint.Snow, -24.0f, 6.3f, mid, 0.9f, 0.4f, 13.2f));
				boxes.Add(new Box("Window jamb", Paint.Cream, -24.2f, 9f, mid - 6.25f, 0.5f, 5.5f, 0.5f));
				boxes.Add(new Box("Window jamb", Paint.Cream, -24.2f, 9f, mid + 6.25f, 0.5f, 5.5f, 0.5f));
				foreach (float pane in new[] { -2f, 2f })
				{
					boxes.Add(new Box("Window mullion", Paint.DarkTimber, -24.25f, 9f, mid + pane, 0.4f, 5f, 0.35f));
				}
				boxes.Add(new Box("Window transom", Paint.DarkTimber, -24.25f, 9f, mid, 0.4f, 0.35f, 12f));
			}
		}

		/// <summary>A square pine wreath with a red bow on a post's road-side face.</summary>
		private static void Wreath(List<Box> boxes, float x, float y, float z)
		{
			const float size = 2.6f, bar = 0.6f;
			boxes.Add(new Box("Wreath", Paint.Pine, x, y + (size - bar) * 0.5f, z, 0.5f, bar, size));
			boxes.Add(new Box("Wreath", Paint.Pine, x, y - (size - bar) * 0.5f, z, 0.5f, bar, size));
			boxes.Add(new Box("Wreath", Paint.Pine, x, y, z + (size - bar) * 0.5f, 0.5f, size - 2f * bar, bar));
			boxes.Add(new Box("Wreath", Paint.Pine, x, y, z - (size - bar) * 0.5f, 0.5f, size - 2f * bar, bar));
			boxes.Add(new Box("Wreath bow", Paint.RedBoard, x + 0.1f, y + size * 0.5f - 0.2f, z, 0.45f, 0.7f, 1.1f));
			boxes.Add(new Box("Wreath berry", Paint.BulbRed, x + 0.1f, y - size * 0.5f + 0.3f, z + 0.5f, 0.4f, 0.35f, 0.35f));
		}

		private static void Partitions(List<Box> boxes, float depth, float center)
		{
			boxes.Add(new Box("Window sill", Paint.Green, Partition, 1.32f, center, 1.25f, 2.64f, depth, true));
			boxes.Add(new Box("Sill trim", Paint.Cream, Partition, 2.75f, center, 1.6f, 0.25f, depth));
			boxes.Add(new Box("Window lintel", Paint.RedBoard, Partition, 13.25f, center, 1.25f, 5.5f, depth, true));
			boxes.Add(new Box("Lintel trim", Paint.Cream, Partition, 10.45f, center, 1.6f, 0.3f, depth));
			float from = Entry;
			foreach (var (open, close) in Windows)
			{
				boxes.Add(new Box("Factory partition", Paint.RedBoard, Partition, 6.3f, (from + open) * 0.5f, 1.25f, 7.4f, open - from, true));
				from = close;
			}
			boxes.Add(new Box("Factory partition", Paint.RedBoard, Partition, 6.3f, (from + Exit) * 0.5f, 1.25f, 7.4f, Exit - from, true));
			foreach (float z in new[] { 67f, 126f, 154f, 211f, 238f, 261f })
			{
				boxes.Add(new Box("Window mullion", Paint.DarkTimber, Partition, 6.35f, z, 1.8f, 7.45f, 0.74f));
			}
		}

		private static void RoofAndTrusses(List<Box> boxes, float depth, float center)
		{
			float length = depth + 4f;
			foreach (bool left in new[] { true, false })
			{
				float x0 = left ? EaveLeft : RidgeX, y0 = left ? Roof : Ridge, x1 = left ? RidgeX : EaveRight, y1 = left ? Ridge : Roof;
				float dx = x1 - x0, dy = y1 - y0, span = (float)Math.Sqrt(dx * dx + dy * dy);
				float roll = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
				// The slab's outward normal (up and out from the ridge), to stack the planks, snow and rafters along it.
				float nx = -dy / span, ny = dx / span;
				float mx = (x0 + x1) * 0.5f, my = (y0 + y1) * 0.5f;
				string side = left ? "Road" : "Factory";
				boxes.Add(new Box(side + " roof planks", Paint.Timber, mx + nx * 0.6f, my + ny * 0.6f, center, span, 1.2f, length, false, 0f, roll));
				boxes.Add(new Box(side + " roof snow", Paint.Snow, mx + nx * 1.6f, my + ny * 1.6f, center, span + 0.6f, 0.8f, length + 0.6f, false, 0f, roll));
				for (float z = Entry + 6f; z < Exit; z += 18f)
				{
					boxes.Add(new Box(side + " rafter", Paint.DarkTimber, mx - nx * 0.45f, my - ny * 0.45f, z, span - 1f, 0.9f, 0.8f, false, 0f, roll));
				}
			}
			boxes.Add(new Box("Ridge beam", Paint.DarkTimber, RidgeX, Ridge - 0.7f, center, 1.4f, 1.4f, length));
			foreach (float z in LampRows)
			{
				boxes.Add(new Box("Tie beam", Paint.DarkTimber, RidgeX, Roof - 0.25f, z, EaveRight - EaveLeft - 2f, 0.9f, 1.2f));
				boxes.Add(new Box("King post", Paint.DarkTimber, RidgeX, (Roof + Ridge) * 0.5f, z, 0.9f, Ridge - Roof, 0.9f));
				foreach (float x in new[] { -5f, 39f })
				{
					boxes.Add(new Box("Queen post", Paint.DarkTimber, x, Roof + 2f, z, 0.8f, 4f, 0.8f));
				}
			}
			// Stepped gable infill under the roof at both ends (the drive-through stays open below the eaves).
			foreach (float z in new[] { Entry, Exit })
			{
				for (int row = 0; row < 8; row++)
				{
					float top = Roof + row + 1f;
					float half = (Ridge - top) / (Ridge - Roof) * (RidgeX - EaveLeft) + 1.2f;
					boxes.Add(new Box("Gable boards", Paint.RedBoard, RidgeX, Roof + row + 0.5f, z, half * 2f, 1f, 1.2f));
				}
				boxes.Add(new Box("Gable trim", Paint.Cream, RidgeX, Roof + 0.15f, z, EaveRight - EaveLeft, 0.3f, 1.5f));
			}
		}

		/// <summary>
		/// Pine swags from pilaster to pilaster along the outer wall and along the partition's lintel, with bulbs under them, above the
		/// GLB dressing's own bulb strings (y about 10 on the outer wall, 11 to 12 on the partition).
		/// </summary>
		private static void Garlands(List<Box> boxes)
		{
			int bulb = 0;
			foreach (float x in new[] { -23.4f, 23.45f })
			{
				const float high = 14.6f, low = 13.4f, drop = 15f;
				for (int i = 0; i + 1 < Pilasters.Length; i++)
				{
					float z = Pilasters[i], spacing = Pilasters[i + 1] - z;
					float len = (float)Math.Sqrt(drop * drop + (high - low) * (high - low));
					float pitch = (float)(Math.Atan2(high - low, drop) * 180.0 / Math.PI);
					boxes.Add(new Box("Garland", Paint.Pine, x, (high + low) * 0.5f, z + drop * 0.5f, 0.8f, 0.8f, len, false, pitch));
					boxes.Add(new Box("Garland", Paint.Pine, x, low, z + spacing * 0.5f, 0.8f, 0.8f, spacing - 2f * drop + 0.4f));
					boxes.Add(new Box("Garland", Paint.Pine, x, (high + low) * 0.5f, z + spacing - drop * 0.5f, 0.8f, 0.8f, len, false, -pitch));
					for (float t = 1.5f; t < spacing - 1f; t += 3f)
					{
						float y = t < drop ? high - (high - low) * t / drop : t > spacing - drop ? low + (high - low) * (t - spacing + drop) / drop : low;
						Paint colour = (bulb++ % 4) switch { 0 => Paint.BulbRed, 1 => Paint.BulbGreen, 2 => Paint.BulbGold, _ => Paint.BulbBlue };
						boxes.Add(new Box("Garland bulb", colour, x, y - 0.75f, z + t, 0.5f, 0.55f, 0.5f));
					}
				}
			}
		}

		/// <summary>Rows of red, green and gold pennants (diamonds) on a line across the aisle, above the trailer's roof.</summary>
		private static void Bunting(List<Box> boxes)
		{
			foreach (float z in BuntingRows)
			{
				boxes.Add(new Box("Bunting line", Paint.DarkTimber, -0.8f, 15.55f, z, 47f, 0.15f, 0.15f));
				int k = 0;
				for (float x = -21.5f; x <= 21.5f; x += 2.6f)
				{
					Paint colour = (k++ % 3) switch { 0 => Paint.RedBoard, 1 => Paint.Green, _ => Paint.Gold };
					boxes.Add(new Box("Pennant", colour, x, 15.05f, z, 0.95f, 0.95f, 0.15f, false, 0f, 45f));
				}
			}
		}

		private static void Lamps(List<Box> boxes)
		{
			foreach (float z in LampRows)
			{
				boxes.Add(new Box("Lantern hanger", Paint.DarkTimber, -5.3f, Roof - 0.95f, z, 0.25f, 0.6f, 0.25f));
				boxes.Add(new Box("Lantern hanger", Paint.DarkTimber, 4.7f, Roof - 0.95f, z, 0.25f, 0.6f, 0.25f));
				boxes.Add(new Box("Lantern frame", Paint.Gold, -0.3f, Roof - 1.35f, z, 11.6f, 0.35f, 2.4f));
				boxes.Add(new Box("Drive-through lamp", Paint.Lamp, -0.3f, Roof - 1.62f, z, 11f, 0.22f, 2f));
				boxes.Add(new Box("Factory lamp", Paint.Lamp, 39f, 12.2f, z, 6f, 0.36f, 2f));
			}
			foreach (float z in TaskRows)
			{
				boxes.Add(new Box("Task fixture casing", Paint.DarkTimber, 45f, 12.76f, z, 7.1f, 0.42f, 2.12f));
				boxes.Add(new Box("Task fixture", Paint.Lamp, 45f, 12.49f, z, 6.7f, 0.18f, 1.76f));
			}
		}
	}
}
