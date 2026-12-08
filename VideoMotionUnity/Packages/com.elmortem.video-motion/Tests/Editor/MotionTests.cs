using System;
using System.IO;
using System.Collections;
using System.Threading;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace VideoMotion.Tests
{
	public sealed class MotionTests
	{
		[Test]
		public void MarkersDefineCommonRange()
		{
			var session = new MotionSession { TwoCameras = true, A = new VideoSource { Marker = 2, Duration = 10 }, B = new VideoSource { Marker = 4.5, Duration = 9 }, Start = 0, End = 4 };
			Assert.That(session.Minimum, Is.EqualTo(-2));
			Assert.That(session.Maximum, Is.EqualTo(4.5));
			session.ValidateRange();
			session.End = 5;
			Assert.Throws<InvalidOperationException>(session.ValidateRange);
		}

		[Test]
		public void MissingFramesKeepTheirTimeline()
		{
			MotionClipData clip = Fixture();
			clip.Frames[2].Valid = false;
			MotionFrame repaired = MotionMath.Sample(clip, 2.0 / 30);
			Assert.That(repaired.Valid, Is.True);
			Assert.That(repaired.Time, Is.EqualTo(2.0 / 30).Within(1e-7));
			Assert.That(repaired.Positions[0].x, Is.EqualTo(0.2).Within(1e-5));
			for (int f = 1; f < clip.Frames.Length - 1; f++)
			{
				clip.Frames[f].Valid = false;
			}
			Assert.That(MotionMath.Sample(clip, 0.2).Valid, Is.False);
			Assert.That(clip.Duration, Is.EqualTo(11.0 / 30).Within(1e-7));
		}

		[Test]
		public void ReflectionPreservesRotatedPoints()
		{
			Quaternion q = Quaternion.Euler(27, -63, 14);
			Vector3 point = new Vector3(0.3f, 0.7f, -0.2f);
			Assert.That(Vector3.Distance(MotionStore.Reflect(q * point), MotionStore.Reflect(q) * MotionStore.Reflect(point)), Is.LessThan(1e-5));
			Assert.That(Quaternion.Angle(q, MotionStore.Reflect(MotionStore.Reflect(q))), Is.LessThan(0.01));
		}

		[Test]
		public void SimilarityFindsRotationScaleAndTranslation()
		{
			var source = new Vector3[40];
			var target = new Vector3[40];
			Quaternion rotation = Quaternion.Euler(16, 135, -12);
			Vector3 translation = new Vector3(-2, 0.3f, 5);
			for (int i = 0; i < source.Length; i++)
			{
				source[i] = new Vector3(Mathf.Sin(i * 1.7f), Mathf.Cos(i * 0.7f), Mathf.Sin(i * 0.37f));
				target[i] = rotation * source[i] * 1.25f + translation;
			}
			var fit = new MergeSettings();
			MotionMath.FitSimilarity(source, target, fit);
			Assert.That(Quaternion.Angle(rotation, fit.Rotation), Is.LessThan(0.03));
			Assert.That(fit.Scale, Is.EqualTo(1.25).Within(1e-4));
			Assert.That(Vector3.Distance(translation, fit.Translation), Is.LessThan(1e-4));
			target[0] += new Vector3(1, -2, 3);
			MotionMath.FitSimilarity(source, target, fit);
			Assert.That(Quaternion.Angle(rotation, fit.Rotation), Is.LessThan(2));
			Assert.That(Mathf.Abs(fit.Scale - 1.25f), Is.LessThan(0.05));
		}

		[Test]
		public void MergeKeepsBoneLengthsAndWeightEndpoints()
		{
			MotionClipData a = Fixture();
			MotionClipData b = Fixture();
			Quaternion turn = Quaternion.Euler(0, 60, 0);
			foreach (MotionFrame frame in b.Frames)
			{
				for (int j = 0; j < frame.Rotations.Length; j++)
				{
					frame.Rotations[j] = turn * frame.Rotations[j];
				}
			}
			var settings = new MergeSettings { Aligned = true, WeightB = 0, SmoothRadius = 0 };
			MotionClipData output = MotionMath.Merge(a, b, settings);
			Assert.That(Quaternion.Angle(output.Frames[3].Rotations[0], a.Frames[3].Rotations[0]), Is.LessThan(0.01));
			settings.WeightB = 1;
			output = MotionMath.Merge(a, b, settings);
			Assert.That(Quaternion.Angle(output.Frames[3].Rotations[0], b.Frames[3].Rotations[0]), Is.LessThan(0.01));
			settings.WeightB = 0.37f;
			settings.SmoothRadius = 3;
			output = MotionMath.Merge(a, b, settings);
			foreach (MotionFrame frame in output.Frames)
			{
				for (int j = 1; j < a.Rig.Parents.Length; j++)
				{
					int parent = a.Rig.Parents[j];
					Assert.That(Vector3.Distance(frame.Positions[j], frame.Positions[parent]), Is.EqualTo(Vector3.Distance(a.Rig.BindPositions[j], a.Rig.BindPositions[parent])).Within(1e-5));
				}
			}
		}

		[Test]
		public void InvalidHierarchyAndNonFiniteDataAreRejected()
		{
			MotionClipData clip = Fixture();
			clip.Rig.Parents[1] = 2;
			Assert.Throws<FormatException>(clip.Validate);
			clip = Fixture();
			clip.Frames[0].Positions[0] = new Vector3(float.NaN, 0, 0);
			Assert.Throws<FormatException>(clip.Validate);
			clip = Fixture();
			clip.Frames[4].Time = clip.Frames[3].Time;
			Assert.Throws<FormatException>(clip.Validate);
		}

		[Test]
		public void WebcamTakesShareTimelineZeroAtTheLaterStart()
		{
			double[] markers = WebcamCapture.SyncMarkers(new[] { 1796754771.125, 1796754771.1625 });
			Assert.That(markers[0], Is.EqualTo(0.0375).Within(1e-6));
			Assert.That(markers[1], Is.EqualTo(0));
			var session = new MotionSession { TwoCameras = true };
			session.A.Marker = markers[0];
			session.B.Marker = markers[1];
			session.A.Duration = 4;
			session.B.Duration = 3.98;
			Assert.That(session.Minimum, Is.EqualTo(0));
			Assert.That(session.Maximum, Is.EqualTo(3.9625).Within(1e-6));
			Assert.That(WebcamCapture.SyncMarkers(new[] { 1796754771.125 }), Is.EqualTo(new[] { 0.0 }));
			Assert.That(WebcamCapture.SyncMarkers(new[] { 5.0, double.NaN }), Is.EqualTo(new[] { 0.0, 0.0 }));
		}

		[Test]
		public void SessionAndMotionRoundTrip()
		{
			string folder = Path.Combine(Path.GetTempPath(), "video-motion-tests-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(folder);
			try
			{
				string path = Path.Combine(folder, "session.json");
				var session = new MotionSession { TwoCameras = true, Start = -0.25, End = 2.5 };
				session.B.Marker = 1.375;
				session.A.Recorded = true;
				MotionStore.Save(path, session);
				session.End = 3;
				MotionStore.Save(path, session);
				MotionSession read = MotionStore.Read<MotionSession>(path);
				Assert.That(read.B.Marker, Is.EqualTo(1.375));
				Assert.That(read.A.Recorded, Is.True);
				Assert.That(read.B.Recorded, Is.False);
				Assert.That(read.End, Is.EqualTo(3));
				Assert.That(File.Exists(path + ".backup"), Is.True);
				MotionStore.Save(Path.Combine(folder, "motion.json"), Fixture());
				MotionClipData clip = MotionStore.ReadClip(Path.Combine(folder, "motion.json"));
				Assert.That(clip.Frames.Length, Is.EqualTo(12));
				Assert.That(clip.Frames[4].Positions[0].x, Is.EqualTo(0.4).Within(1e-6));
			}
			finally
			{
				Directory.Delete(folder, true);
			}
		}

		[Test]
		public void ExportedClipSamplesOriginalPose()
		{
			MotionClipData source = Fixture();
			AnimationClip clip = MotionExport.CreateAnimation(source);
			using (var view = new MotionRigView(source.Rig, Color.white))
			{
				try
				{
					clip.SampleAnimation(view.Root, (float)source.Frames[5].Time);
					for (int j = 0; j < view.Bones.Length; j++)
					{
						Assert.That(Vector3.Distance(view.Bones[j].position, source.Frames[5].Positions[j]), Is.LessThan(1e-4));
						Assert.That(Quaternion.Angle(view.Bones[j].rotation, source.Frames[5].Rotations[j]), Is.LessThan(0.05));
					}
					Quaternion original = Quaternion.AngleAxis(31, Vector3.forward) * Quaternion.AngleAxis(-22, Vector3.right) * Quaternion.AngleAxis(58, Vector3.up);
					Vector3 euler = MotionExport.EulerZxy(original);
					Quaternion rebuilt = Quaternion.AngleAxis(euler.z, Vector3.forward) * Quaternion.AngleAxis(euler.x, Vector3.right) * Quaternion.AngleAxis(euler.y, Vector3.up);
					Assert.That(Quaternion.Angle(original, rebuilt), Is.LessThan(0.03));
				}
				finally
				{
					UnityEngine.Object.DestroyImmediate(clip);
				}
			}
		}

		[Test]
		public void BvhReconstructsPoseWithNonIdentityBindRotations()
		{
			MotionClipData clip = Fixture();
			for (int j = 0; j < clip.Rig.Parents.Length; j++)
			{
				clip.Rig.BindRotations[j] = Quaternion.Euler(j * 11, 17 - j * 5, j * 23);
			}
			Vector3[] offsets = MotionMath.Offsets(clip.Rig);
			foreach (MotionFrame frame in clip.Frames)
			{
				for (int j = 0; j < clip.Rig.Parents.Length; j++)
				{
					frame.Rotations[j] = frame.Rotations[j] * Quaternion.Euler(0, 0, j == 1 || j == 2 ? (float)frame.Time * 80 : 0) * clip.Rig.BindRotations[j];
					int parent = clip.Rig.Parents[j];
					if (parent >= 0)
					{
						frame.Positions[j] = frame.Positions[parent] + frame.Rotations[parent] * offsets[j];
					}
				}
			}
			string path = Path.Combine(Path.GetTempPath(), "video-motion-" + Guid.NewGuid().ToString("N") + ".bvh");
			try
			{
				MotionExport.Bvh(clip, path);
				string[] lines = File.ReadAllLines(path);
				int start = Array.FindIndex(lines, line => line.StartsWith("Frame Time:")) + 1;
				Assert.That(start, Is.GreaterThan(1));
				var offsetsBvh = new Vector3[clip.Rig.Parents.Length];
				int index = -1;
				bool pending = false;
				foreach (string line in lines)
				{
					string value = line.Trim();
					if (value.StartsWith("ROOT ") || value.StartsWith("JOINT "))
					{
						index++;
						pending = true;
					}
					if (pending && value.StartsWith("OFFSET "))
					{
						string[] values = value.Split(' ');
						offsetsBvh[index] = new Vector3(Parse(values[1]), Parse(values[2]), Parse(values[3]));
						pending = false;
					}
				}
				for (int f = 0; f < clip.Frames.Length; f++)
				{
					string[] values = lines[start + f].Split(' ');
					var positions = new Vector3[clip.Rig.Parents.Length];
					var rotations = new Quaternion[positions.Length];
					for (int j = 0; j < positions.Length; j++)
					{
						int channel = 3 + j * 3;
						Quaternion local = Quaternion.AngleAxis(Parse(values[channel]), Vector3.forward) * Quaternion.AngleAxis(Parse(values[channel + 1]), Vector3.right) * Quaternion.AngleAxis(Parse(values[channel + 2]), Vector3.up);
						int parent = clip.Rig.Parents[j];
						rotations[j] = parent < 0 ? local : rotations[parent] * local;
						positions[j] = parent < 0 ? new Vector3(Parse(values[0]), Parse(values[1]), Parse(values[2])) : positions[parent] + rotations[parent] * offsetsBvh[j];
						Assert.That(Vector3.Distance(positions[j], MotionStore.Reflect(clip.Frames[f].Positions[j])), Is.LessThan(0.0001f));
						Quaternion expected = MotionStore.Reflect(clip.Frames[f].Rotations[j] * Quaternion.Inverse(clip.Rig.BindRotations[j]));
						Assert.That(Quaternion.Angle(rotations[j], expected), Is.LessThan(0.06f));
					}
				}
			}
			finally
			{
				File.Delete(path);
			}
		}

		[UnityTest]
		public IEnumerator ScriptApiPersistsCancellationAndReturnsDetachedSnapshots()
		{
			string previous = VideoMotionApi.GetStatus().SessionPath;
			string folder = Path.Combine(Path.GetTempPath(), "video-motion-api-" + Guid.NewGuid().ToString("N"));
			string path = Path.Combine(folder, "session.json");
			try
			{
				VideoMotionApi.CreateSession(path, new MotionSettings());
				Assert.Throws<IOException>(() => VideoMotionApi.CreateSession(path, new MotionSettings()));
				MotionSession detached = VideoMotionApi.GetSession();
				detached.Settings.Fps = 10;
				Assert.That(VideoMotionApi.GetSession().Settings.Fps, Is.EqualTo(30));
				using (var cancellation = new CancellationTokenSource())
				{
					cancellation.Cancel();
					var task = VideoMotionApi.CaptureAsync(true, false, cancellation.Token);
					while (!task.IsCompleted)
					{
						yield return null;
					}
					Assert.That(task.IsCanceled, Is.True);
				}
				MotionEditorStatus status = VideoMotionApi.GetStatus();
				Assert.That(status.Busy, Is.False);
				Assert.That(status.Job.State, Is.EqualTo("Cancelled"));
				Assert.That(status.Job.Id, Is.Not.Empty);
				Assert.That(MotionStore.Read<MotionSession>(path).Job.Id, Is.EqualTo(status.Job.Id));
				Assert.Throws<ArgumentException>(() => VideoMotionApi.Cancel("a-different-job"));
				VideoMotionApi.OpenSession(path);
				Assert.That(VideoMotionApi.GetStatus().Job.State, Is.EqualTo("Cancelled"));
				Assert.That(VideoMotionApi.GetStatusJson(), Does.Contain("Cancelled"));
			}
			finally
			{
				if (File.Exists(previous))
				{
					VideoMotionApi.OpenSession(previous);
				}
				else
				{
					VideoMotionApi.OpenWindow().Close();
					EditorPrefs.DeleteKey("VideoMotion.LastSession");
				}
				Directory.Delete(folder, true);
			}
		}

		[Test]
		public void PreviewMeshFollowsArticulatedBonesWithoutPlayerLoop()
		{
			var rig = new MotionRig
			{
				Names = new[] { "Root", "Arm", "Tip" }, Parents = new[] { -1, 0, 1 },
				BindPositions = new[] { Vector3.zero, Vector3.up, new Vector3(1, 1, 0) },
				BindRotations = new[] { Quaternion.identity, Quaternion.identity, Quaternion.identity },
				Vertices = new[] { new Vector3(1, 1, 0), new Vector3(1, 1.1f, 0), new Vector3(1, 1, 0.1f) },
				Triangles = new[] { 0, 1, 2 },
				SkinJoints = new[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 },
				SkinWeights = new[] { 1f, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 }
			};
			var frame = new MotionFrame { Valid = true, Positions = (Vector3[])rig.BindPositions.Clone(), Rotations = (Quaternion[])rig.BindRotations.Clone() };
			using (var view = new MotionRigView(rig, Color.green, true))
			{
				view.Apply(frame, true, false);
				Vector3 first = view.PosedMesh.vertices[0];
				Assert.That(Vector3.Distance(first, new Vector3(1, 1, 0)), Is.LessThan(0.00001));
				frame.Rotations[1] = frame.Rotations[2] = Quaternion.Euler(0, 0, 90);
				frame.Positions[2] = new Vector3(0, 2, 0);
				view.Apply(frame, true, false);
				Vector3 second = view.PosedMesh.vertices[0];
				Assert.That(Vector3.Distance(second, view.Bones[2].position), Is.LessThan(0.00001));
				Assert.That(Vector3.Distance(first, second), Is.GreaterThan(1));
				view.Apply(frame, false, true);
				view.Apply(frame, true, false);
				Assert.That(Vector3.Distance(view.PosedMesh.vertices[0], second), Is.LessThan(0.00001));
			}
		}

		[Test]
		public void FloorLevelsCaptureFromTiltedCamera()
		{
			var rig = new MotionRig
			{
				Names = new[] { "Hips", "LeftFoot", "RightFoot", "Head" }, Parents = new[] { -1, 0, 0, 0 },
				BindPositions = new[] { new Vector3(0, 0.95f, 0), new Vector3(0.12f, 0.06f, 0), new Vector3(-0.12f, 0.06f, 0), new Vector3(0, 1.7f, 0) },
				BindRotations = new[] { Quaternion.identity, Quaternion.identity, Quaternion.identity, Quaternion.identity },
				Vertices = new[] { new Vector3(0.1f, 0, -0.05f), new Vector3(0.14f, 0, 0.17f), new Vector3(-0.1f, 0, -0.05f), new Vector3(-0.14f, 0, 0.17f), new Vector3(0, 1.8f, 0) },
				Triangles = new[] { 0, 1, 4, 2, 3, 4 },
				SkinJoints = new[] { 1, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0 },
				SkinWeights = new[] { 1f, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 }
			};
			Quaternion tilt = Quaternion.Euler(18, 25, -6);
			var offset = new Vector3(0.3f, -1.4f, 4);
			var clip = new MotionClipData { Rig = rig, Width = 1920, Height = 1080, Fov = 50, Frames = new MotionFrame[60] };
			for (int f = 0; f < clip.Frames.Length; f++)
			{
				Quaternion sway = Quaternion.Euler(0, 30, (f % 3 - 1) * 3);
				var frame = new MotionFrame { Valid = true, Time = f / 30.0, Positions = new Vector3[4], Rotations = new Quaternion[4] };
				for (int j = 0; j < 4; j++)
				{
					frame.Positions[j] = tilt * (sway * rig.BindPositions[j] + Vector3.right * f * 0.01f) + offset;
					frame.Rotations[j] = tilt * sway;
				}
				clip.Frames[f] = frame;
			}
			var ground = new MotionGround();
			MotionFloor.Estimate(clip, ground);
			Assert.That(ground.Estimated, Is.True);
			Assert.That(Vector3.Angle(ground.Normal, tilt * Vector3.up), Is.LessThan(0.5f));
			Assert.That(ground.CameraHeight, Is.EqualTo(-(Quaternion.Inverse(tilt) * offset).y).Within(0.02));
			MotionClipData level = MotionFloor.Apply(clip, ground);
			foreach (MotionFrame frame in level.Frames)
			{
				Assert.That(frame.Positions[1].y, Is.EqualTo(0.06f).Within(0.02));
				Assert.That(frame.Positions[2].y, Is.EqualTo(0.06f).Within(0.02));
			}
			MotionFrame upright = level.Frames[1];
			Assert.That(Vector3.Angle(upright.Positions[3] - upright.Positions[0], Vector3.up), Is.LessThan(0.5f));
			Assert.That(new Vector2(level.Frames[0].Positions[0].x, level.Frames[0].Positions[0].z).magnitude, Is.LessThan(0.001f));
			ground.Level = false;
			MotionFloor.Compose(ground);
			Assert.That(Vector3.Angle(ground.FloorRotation * Vector3.up, tilt * Vector3.up), Is.LessThan(0.5f));
			Assert.That(MotionFloor.Apply(clip, ground).Frames[5].Positions[0], Is.EqualTo(clip.Frames[5].Positions[0]));
		}

		private static float Parse(string value) => float.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

		private static MotionClipData Fixture()
		{
			var clip = new MotionClipData
			{
				Rig = new MotionRig
				{
					Parents = new[] { -1, 0, 1, 0 },
					Names = new[] { "Hips", "Spine", "Head", "Leg" },
					BindPositions = new[] { Vector3.up, Vector3.up * 1.3f, Vector3.up * 1.7f, new Vector3(0.2f, 0.5f, 0) },
					BindRotations = new[] { Quaternion.identity, Quaternion.identity, Quaternion.identity, Quaternion.identity }
				},
				Frames = new MotionFrame[12]
			};
			for (int f = 0; f < clip.Frames.Length; f++)
			{
				Quaternion rotation = Quaternion.Euler(0, f * 2, 0);
				var frame = new MotionFrame { Valid = true, Time = f / 30.0, SourceTime = 4 + f / 30.0, Positions = new Vector3[4], Rotations = new Quaternion[4] };
				for (int j = 0; j < 4; j++)
				{
					frame.Positions[j] = rotation * clip.Rig.BindPositions[j] + Vector3.right * f * 0.1f;
					frame.Rotations[j] = rotation;
				}
				clip.Frames[f] = frame;
			}
			return clip;
		}
	}
}
