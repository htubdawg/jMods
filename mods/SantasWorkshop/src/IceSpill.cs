namespace HalfGripSantasWorkshop
{
	/// <summary>The ice mesh and grip check use the same triangle fan in road-local units.</summary>
	internal static class IceSpill
	{
		internal const float Grip = 0.14f;
		internal const float Life = 4f;
		internal const float RollTime = 1.26f;
		internal const float SlickWidthScale = 0.8f, SlickLengthScale = 0.87f;
		internal static readonly (float X, float Z)[] Rim =
		{
			(-0.8f, -13.5f), (-3.3f, -10.8f), (-5.4f, -10.1f), (-4.3f, -7.2f),
			(-6.5f, -5.8f), (-7.1f, -2.2f), (-5.8f, 0.8f), (-7.3f, 3.6f),
			(-6.1f, 6.5f), (-3.8f, 7.9f), (-2.9f, 10.6f), (-1.1f, 10.3f),
			(0.7f, 15.6f), (2.4f, 13.7f), (2.7f, 9.6f), (4.8f, 8.1f),
			(4.1f, 5.1f), (6.4f, 3.7f), (7.2f, 1.6f), (6.1f, -0.6f),
			(4.7f, -2.1f), (4f, -4f), (6.4f, -7.9f), (5.2f, -9.3f),
			(2.5f, -7.9f), (0.9f, -9.1f),
		};

		internal static bool Contains(float x, float z)
		{
			for (int i = 0; i < Rim.Length; i++)
			{
				var a = Rim[i];
				var b = Rim[(i + 1) % Rim.Length];
				if (Cross(a.X, a.Z, x, z) <= 0f && Cross(x, z, b.X, b.Z) <= 0f &&
					Cross(b.X - a.X, b.Z - a.Z, x - a.X, z - a.Z) <= 0f)
				{
					return true;
				}
			}
			return false;
		}

		private static float Cross(float ax, float az, float bx, float bz) => ax * bz - az * bx;
	}
}
