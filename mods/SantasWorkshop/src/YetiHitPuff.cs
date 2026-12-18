// Hit puff adaptation from htubdawg/HalfGripOpenWorld, OpenWorld/src/Patches.cs at e3abf22fee80d1deac9aeefc391f863dfa99f1fa.
using UnityEngine;

namespace HalfGripSantasWorkshop
{
	internal static class YetiHitPuff
	{
		internal static void Tint(GameObject puff)
		{
			if (puff == null)
			{
				return;
			}
			try
			{
				foreach (ParticleSystem ps in puff.GetComponentsInChildren<ParticleSystem>(true))
				{
					ParticleSystem.MainModule main = ps.main;
					main.startColor = Red(main.startColor);
					ParticleSystem.ColorOverLifetimeModule life = ps.colorOverLifetime;
					if (life.enabled)
					{
						life.color = Red(life.color);
					}
					ParticleSystem.ColorBySpeedModule bySpeed = ps.colorBySpeed;
					if (bySpeed.enabled)
					{
						bySpeed.color = Red(bySpeed.color);
					}
					ParticleSystem.TrailModule trails = ps.trails;
					if (trails.enabled)
					{
						trails.colorOverLifetime = Red(trails.colorOverLifetime);
						trails.colorOverTrail = Red(trails.colorOverTrail);
					}
					ParticleSystem.LightsModule lights = ps.lights;
					if (lights.enabled && lights.light != null)
					{
						lights.useParticleColor = true;
					}
				}
				foreach (Light l in puff.GetComponentsInChildren<Light>(true))
				{
					l.color = Red(l.color);
				}
				foreach (TrailRenderer t in puff.GetComponentsInChildren<TrailRenderer>(true))
				{
					t.colorGradient = Red(t.colorGradient);
				}
				foreach (LineRenderer line in puff.GetComponentsInChildren<LineRenderer>(true))
				{
					line.colorGradient = Red(line.colorGradient);
				}
				MaterialPropertyBlock block = new MaterialPropertyBlock();
				foreach (Renderer r in puff.GetComponentsInChildren<Renderer>(true))
				{
					Material m = r.sharedMaterial;
					if (m == null)
					{
						continue;
					}
					r.GetPropertyBlock(block);
					foreach (string name in TintNames)
					{
						if (m.HasProperty(name))
						{
							block.SetColor(name, Red(m.GetColor(name)));
						}
					}
					r.SetPropertyBlock(block);
					block.Clear();
				}
			}
			catch (System.Exception e)
			{
				Mod.Log.LogWarning("Workshop: the hit puff could not be turned red. " + e.Message);
			}
		}

		private static readonly string[] TintNames = { "_Color", "_TintColor", "_BaseColor", "_EmissionColor" };

		/// <summary>A colour turned blood red with its brightness (its brightest channel, so HDR glow stays bright) and alpha kept.</summary>
		private static Color Red(Color c)
		{
			float v = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
			return new Color(v * 0.85f, v * 0.05f, v * 0.04f, c.a);
		}

		private static Gradient Red(Gradient g)
		{
			if (g == null)
			{
				return null;
			}
			GradientColorKey[] keys = g.colorKeys;
			for (int i = 0; i < keys.Length; i++)
			{
				keys[i].color = Red(keys[i].color);
			}
			Gradient r = new Gradient { mode = g.mode };
			r.SetKeys(keys, g.alphaKeys);
			return r;
		}

		private static ParticleSystem.MinMaxGradient Red(ParticleSystem.MinMaxGradient m)
		{
			switch (m.mode)
			{
				case ParticleSystemGradientMode.Color:
					return new ParticleSystem.MinMaxGradient(Red(m.color));
				case ParticleSystemGradientMode.TwoColors:
					return new ParticleSystem.MinMaxGradient(Red(m.colorMin), Red(m.colorMax));
				case ParticleSystemGradientMode.TwoGradients:
					return new ParticleSystem.MinMaxGradient(Red(m.gradientMin), Red(m.gradientMax));
				default:
					// Gradient, and RandomColor (a colour picked from the gradient).
					return new ParticleSystem.MinMaxGradient(Red(m.gradient)) { mode = m.mode };
			}
		}
	}
}
