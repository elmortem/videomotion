using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace VideoMotion
{
	public static class MotionExport
	{
		public static void Check(MotionClipData clip)
		{
			clip.Validate();
			foreach (MotionFrame frame in clip.Frames)
			{
				if (!frame.Valid)
				{
					throw new InvalidOperationException("The result has a tracking gap. Choose a shorter range or provide the second camera for these frames.");
				}
			}
		}

		public static void Json(MotionClipData clip, string path)
		{
			clip.Validate();
			MotionStore.Save(path, clip);
		}

		public static void Bvh(MotionClipData clip, string path)
		{
			Check(clip);
			MotionRig rig = clip.Rig;
			var output = new StringBuilder("HIERARCHY\n");
			var order = new System.Collections.Generic.List<int>();
			WriteJoint(output, rig, 0, 0, order);
			output.AppendLine("MOTION");
			output.AppendLine("Frames: " + clip.Frames.Length);
			output.AppendLine("Frame Time: " + Number(1.0 / clip.Fps));
			var previous = new Vector3[rig.Parents.Length];
			for (int f = 0; f < clip.Frames.Length; f++)
			{
				MotionFrame frame = clip.Frames[f];
				Vector3 position = MotionStore.Reflect(frame.Positions[0]);
				output.Append(Number(position.x)).Append(' ').Append(Number(position.y)).Append(' ').Append(Number(position.z));
				foreach (int joint in order)
				{
					Quaternion delta = frame.Rotations[joint] * Quaternion.Inverse(rig.BindRotations[joint]);
					int parent = rig.Parents[joint];
					if (parent >= 0)
					{
						Quaternion parentDelta = frame.Rotations[parent] * Quaternion.Inverse(rig.BindRotations[parent]);
						delta = Quaternion.Inverse(parentDelta) * delta;
					}
					Vector3 euler = EulerZxy(MotionStore.Reflect(delta));
					if (f > 0)
					{
						euler = new Vector3(Unwrap(euler.x, previous[joint].x), Unwrap(euler.y, previous[joint].y), Unwrap(euler.z, previous[joint].z));
					}
					previous[joint] = euler;
					output.Append(' ').Append(Number(euler.z)).Append(' ').Append(Number(euler.x)).Append(' ').Append(Number(euler.y));
				}
				output.AppendLine();
			}
			File.WriteAllText(path, output.ToString(), new UTF8Encoding(false));
		}

		private static void WriteJoint(StringBuilder output, MotionRig rig, int joint, int depth, System.Collections.Generic.List<int> order)
		{
			order.Add(joint);
			string indent = new string('\t', depth);
			output.AppendLine(indent + (depth == 0 ? "ROOT " : "JOINT ") + rig.Names[joint]);
			output.AppendLine(indent + "{");
			int parent = rig.Parents[joint];
			Vector3 offset = parent < 0 ? Vector3.zero : MotionStore.Reflect(rig.BindPositions[joint] - rig.BindPositions[parent]);
			output.AppendLine(indent + "\tOFFSET " + Number(offset.x) + " " + Number(offset.y) + " " + Number(offset.z));
			output.AppendLine(indent + (depth == 0 ? "\tCHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation" : "\tCHANNELS 3 Zrotation Xrotation Yrotation"));
			bool children = false;
			for (int j = joint + 1; j < rig.Parents.Length; j++)
			{
				if (rig.Parents[j] == joint)
				{
					children = true;
					WriteJoint(output, rig, j, depth + 1, order);
				}
			}
			if (!children)
			{
				output.AppendLine(indent + "\tEnd Site\n" + indent + "\t{\n" + indent + "\t\tOFFSET 0 0.01 0\n" + indent + "\t}");
			}
			output.AppendLine(indent + "}");
		}

		public static Vector3 EulerZxy(Quaternion rotation)
		{
			Matrix4x4 matrix = Matrix4x4.Rotate(rotation.normalized);
			float x = Mathf.Asin(Mathf.Clamp(matrix.m21, -1, 1));
			float z;
			float y;
			if (Mathf.Abs(Mathf.Cos(x)) > 0.00001f)
			{
				z = Mathf.Atan2(-matrix.m01, matrix.m11);
				y = Mathf.Atan2(-matrix.m20, matrix.m22);
			}
			else
			{
				z = Mathf.Atan2(matrix.m10, matrix.m00);
				y = 0;
			}
			return new Vector3(x, y, z) * Mathf.Rad2Deg;
		}

		public static AnimationClip CreateAnimation(MotionClipData data)
		{
			Check(data);
			var clip = new AnimationClip { name = "Capture", frameRate = data.Fps, legacy = true };
			string[] paths = JointPaths(data.Rig);
			for (int j = 0; j < data.Rig.Parents.Length; j++)
			{
				var channels = new Keyframe[7][];
				for (int c = 0; c < channels.Length; c++)
				{
					channels[c] = new Keyframe[data.Frames.Length];
				}
				Quaternion previous = Quaternion.identity;
				for (int f = 0; f < data.Frames.Length; f++)
				{
					MotionFrame frame = data.Frames[f];
					int parent = data.Rig.Parents[j];
					Vector3 position = parent < 0 ? frame.Positions[j] : Quaternion.Inverse(frame.Rotations[parent]) * (frame.Positions[j] - frame.Positions[parent]);
					Quaternion rotation = MotionMath.LocalRotation(frame, data.Rig, j);
					if (f > 0 && Quaternion.Dot(previous, rotation) < 0)
					{
						rotation = new Quaternion(-rotation.x, -rotation.y, -rotation.z, -rotation.w);
					}
					previous = rotation;
					float[] values = { position.x, position.y, position.z, rotation.x, rotation.y, rotation.z, rotation.w };
					for (int c = 0; c < values.Length; c++)
					{
						channels[c][f] = new Keyframe((float)frame.Time, values[c]);
					}
				}
				string[] properties = { "localPosition.x", "localPosition.y", "localPosition.z", "localRotation.x", "localRotation.y", "localRotation.z", "localRotation.w" };
				for (int c = 0; c < channels.Length; c++)
				{
					var curve = new AnimationCurve(channels[c]);
					for (int f = 0; f < curve.length; f++)
					{
						AnimationUtility.SetKeyLeftTangentMode(curve, f, AnimationUtility.TangentMode.Linear);
						AnimationUtility.SetKeyRightTangentMode(curve, f, AnimationUtility.TangentMode.Linear);
					}
					clip.SetCurve(paths[j], typeof(Transform), properties[c], curve);
				}
			}
			clip.EnsureQuaternionContinuity();
			return clip;
		}

		public static string[] JointPaths(MotionRig rig)
		{
			var paths = new string[rig.Parents.Length];
			for (int j = 0; j < paths.Length; j++)
			{
				paths[j] = rig.Parents[j] < 0 ? rig.Names[j] : paths[rig.Parents[j]] + "/" + rig.Names[j];
			}
			return paths;
		}

		public static MotionExportResult UnityAsset(MotionClipData data, string path)
		{
			Check(data);
			path = path.Replace('\\', '/');
			if (!path.StartsWith("Assets/", StringComparison.Ordinal) || path.Contains("/../") || path.Contains("/./") || path.Contains(":") || !path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
			{
				throw new ArgumentException("Provide a project path Assets/.../name.anim.", nameof(path));
			}
			string[] folders = Path.GetDirectoryName(path).Replace('\\', '/').Split('/');
			string current = "Assets";
			for (int i = 1; i < folders.Length; i++)
			{
				string next = current + "/" + folders[i];
				if (!AssetDatabase.IsValidFolder(next))
				{
					AssetDatabase.CreateFolder(current, folders[i]);
				}
				current = next;
			}
			path = AssetDatabase.GenerateUniqueAssetPath(path);
			var result = new MotionExportResult { ClipPath = path };
			string folder = Path.GetDirectoryName(path).Replace('\\', '/');
			string stem = Path.GetFileNameWithoutExtension(path);
			AnimationClip clip = CreateAnimation(data);
			clip.name = stem;
			AssetDatabase.CreateAsset(clip, path);
			using (var view = new MotionRigView(data.Rig, new Color(0.65f, 0.75f, 0.68f)))
			{
				view.Apply(data.Frames[0], true, false);
				GameObject root = view.Root;
				foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
				{
					transform.gameObject.hideFlags = HideFlags.None;
				}
				foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
				{
					if (transform.name.StartsWith("Bone ", StringComparison.Ordinal))
					{
						UnityEngine.Object.DestroyImmediate(transform.gameObject);
					}
				}
				if (view.Mesh != null)
				{
					Mesh mesh = UnityEngine.Object.Instantiate(view.Mesh);
					mesh.hideFlags = HideFlags.None;
					result.MeshPath = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + stem + "-mesh.asset");
					AssetDatabase.CreateAsset(mesh, result.MeshPath);
					Material material = UnityEngine.Object.Instantiate(view.Material);
					material.hideFlags = HideFlags.None;
					result.MaterialPath = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + stem + "-material.mat");
					AssetDatabase.CreateAsset(material, result.MaterialPath);
					SkinnedMeshRenderer renderer = root.GetComponentInChildren<SkinnedMeshRenderer>();
					renderer.sharedMesh = mesh;
					renderer.sharedMaterial = material;
				}
				Animation animation = root.AddComponent<Animation>();
				animation.AddClip(clip, clip.name);
				animation.clip = clip;
				animation.playAutomatically = true;
				result.RigPath = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + stem + "-rig.prefab");
				PrefabUtility.SaveAsPrefabAsset(root, result.RigPath);
			}
			AssetDatabase.SaveAssets();
			return result;
		}

		private static float Unwrap(float value, float previous) => previous + Mathf.DeltaAngle(previous, value);
		private static string Number(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
	}
}
