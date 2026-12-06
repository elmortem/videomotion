using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace VideoMotion
{
	public static class MotionStore
	{
		public static void Save<T>(string path, T value)
		{
			string full = Path.GetFullPath(path);
			Directory.CreateDirectory(Path.GetDirectoryName(full));
			string temporary = full + ".writing-" + Guid.NewGuid().ToString("N");
			File.WriteAllText(temporary, JsonUtility.ToJson(value, true), new UTF8Encoding(false));
			if (File.Exists(full))
			{
				File.Replace(temporary, full, full + ".backup");
			}
			else
			{
				File.Move(temporary, full);
			}
		}

		public static T Read<T>(string path)
		{
			T value = JsonUtility.FromJson<T>(File.ReadAllText(path));
			if (value == null)
			{
				throw new FormatException("Empty file: " + path);
			}
			return value;
		}

		public static MotionClipData ReadClip(string path)
		{
			MotionClipData clip = Read<MotionClipData>(path);
			clip.Validate(true);
			if (clip.CoordinateSystem == "gltf-y-up-m")
			{
				clip.CameraPosition = Reflect(clip.CameraPosition);
				clip.CameraRotation = Reflect(clip.CameraRotation);
				for (int j = 0; j < clip.Rig.BindPositions.Length; j++)
				{
					clip.Rig.BindPositions[j] = Reflect(clip.Rig.BindPositions[j]);
					clip.Rig.BindRotations[j] = Reflect(clip.Rig.BindRotations[j]);
				}
				for (int i = 0; i < clip.Rig.Vertices.Length; i++)
				{
					clip.Rig.Vertices[i] = Reflect(clip.Rig.Vertices[i]);
				}
				for (int i = 0; i < clip.Rig.Triangles.Length; i += 3)
				{
					int temp = clip.Rig.Triangles[i + 1];
					clip.Rig.Triangles[i + 1] = clip.Rig.Triangles[i + 2];
					clip.Rig.Triangles[i + 2] = temp;
				}
				foreach (MotionFrame frame in clip.Frames)
				{
					if (!frame.Valid)
					{
						continue;
					}
					for (int j = 0; j < frame.Positions.Length; j++)
					{
						frame.Positions[j] = Reflect(frame.Positions[j]);
						frame.Rotations[j] = Reflect(frame.Rotations[j]);
					}
				}
				clip.CoordinateSystem = "unity-y-up-m";
			}
			clip.Validate();
			return clip;
		}

		public static Vector3 Reflect(Vector3 value) => new Vector3(value.x, value.y, -value.z);
		public static Quaternion Reflect(Quaternion value) => new Quaternion(-value.x, -value.y, value.z, value.w);

		public static string Signature(VideoSource source, MotionSession session)
		{
			MotionSettings settings = session.Settings;
			string text = "capture-2|" + settings.Fps + "|" + settings.Resolution + "|" + settings.RefineHands + "|" + Number(settings.ManualFov) + "|" + Identity(source.Path) + "|" + Number(source.Marker + session.Start) + "|" + Number(session.End - session.Start);
			return Hash(text);
		}

		public static string SourceKey(VideoSource source) => Hash("source-1|" + Identity(source.Path));

		private static string Identity(string path)
		{
			var info = new FileInfo(path);
			return info.FullName + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks;
		}

		private static string Number(double value) => value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

		private static string Hash(string text)
		{
			using (SHA256 hash = SHA256.Create())
			{
				return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
			}
		}
	}
}
