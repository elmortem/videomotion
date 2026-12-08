import sys
import os
import re
import json
import time
import shutil
import tempfile
import threading
from fractions import Fraction

if len(sys.argv) > 1 and os.path.isdir(sys.argv[1]):
	sys.path.insert(0, sys.argv[1])

PREVIEW_FILES = 8


class Output:
	# The only writer of stdout. Other threads queue messages and never block on the pipe.
	def __init__(self):
		self.condition = threading.Condition()
		self.events = []
		self.frame = None
		self.writing = False
		threading.Thread(target=self.run, daemon=True).start()

	def event(self, value):
		with self.condition:
			self.events.append(value)
			self.condition.notify_all()

	def latest(self, value):
		with self.condition:
			self.frame = value
			self.condition.notify_all()

	def run(self):
		while True:
			with self.condition:
				while not self.events and self.frame is None:
					self.condition.wait()
				pending = self.events + ([self.frame] if self.frame is not None else [])
				self.events = []
				self.frame = None
				self.writing = True
			try:
				for value in pending:
					print(json.dumps(value, separators=(",", ":")), flush=True)
			except Exception:
				pass
			with self.condition:
				self.writing = False
				self.condition.notify_all()

	def drain(self, seconds):
		deadline = time.time() + seconds
		with self.condition:
			while (self.events or self.writing) and time.time() < deadline:
				self.condition.wait(0.05)


output = None


def emit(value):
	if output is None:
		print(json.dumps(value, separators=(",", ":")), flush=True)
	else:
		output.event(value)


def list_devices():
	import av
	import av.logging
	av.logging.set_level(av.logging.INFO)
	with av.logging.Capture(True) as logs:
		try:
			av.open("dummy", format="dshow", options={"list_devices": "true"})
		except Exception:
			pass
	av.logging.set_level(av.logging.ERROR)
	text = "".join(str(entry[2]) for entry in logs if entry[1] == "dshow")
	found = []
	for name, kinds, identifier in re.findall(r'"([^"\n]+)"\s*\(([^)\n]*)\)\s*Alternative name\s*"([^"\n]+)"', text):
		if "video" in kinds:
			found.append((name, identifier))
	if not found and "DirectShow video devices" in text:
		section = text.split("DirectShow video devices", 1)[1].split("DirectShow audio devices", 1)[0]
		found = re.findall(r'"([^"\n]+)"\s*Alternative name\s*"([^"\n]+)"', section)
	devices = []
	for index, (name, identifier) in enumerate(found):
		same = sum(1 for other, _ in found[:index] if other == name)
		devices.append({"Name": name if same == 0 else name + " (" + str(same + 1) + ")", "Id": identifier})
	return devices


def open_device(device, width, height, fps):
	import av
	import av.logging
	av.logging.set_level(av.logging.ERROR)
	size = str(width) + "x" + str(height)
	attempts = [
		{"video_size": size, "framerate": str(fps), "vcodec": "mjpeg"},
		{"video_size": size, "framerate": str(fps)},
		{"video_size": size},
		{},
	]
	error = None
	for options in attempts:
		options["rtbufsize"] = "256M"
		# Device timestamps of many webcams count frames at the nominal rate even when exposure lowers the real rate.
		options["use_video_device_timestamps"] = "0"
		try:
			return av.open("video=" + device, format="dshow", options=options)
		except Exception as failure:
			error = failure
	raise RuntimeError("Cannot open the webcam: " + str(error))


class Smoother:
	# Wall-clock frame times arrive quantized to the system timer. Track the frame period and phase without drift.
	def __init__(self):
		self.estimate = None
		self.period = None

	def __call__(self, raw):
		if self.estimate is None:
			self.estimate = raw
			return raw
		if self.period is None:
			self.period = max(0.005, raw - self.estimate)
			self.estimate = raw
			return raw
		predicted = self.estimate + self.period
		error = raw - predicted
		if abs(error) > max(0.05, self.period):
			self.estimate = raw
			return raw
		self.period = max(0.005, self.period + 0.05 * error)
		self.estimate = max(self.estimate + 0.001, predicted + 0.2 * error)
		return self.estimate


class Recorder:
	def __init__(self, path, width, height, fps):
		import av
		from av.video.reformatter import VideoReformatter
		self.path = path
		self.partial = path + ".partial"
		self.width = width - width % 2
		self.height = height - height % 2
		self.reformatter = VideoReformatter()
		self.container = av.open(self.partial, "w", format="mp4")
		self.stream = None
		for codec, options in (("libx264", {"preset": "veryfast", "crf": "18", "g": str(fps), "bf": "0"}), ("mpeg4", {"qscale": "2", "g": str(fps), "bf": "0"})):
			if codec in av.codecs_available:
				self.stream = self.container.add_stream(codec, rate=fps, options=options)
				break
		if self.stream is None:
			raise RuntimeError("No H.264 or MPEG-4 encoder in this PyAV build.")
		self.stream.width = self.width
		self.stream.height = self.height
		self.stream.pix_fmt = "yuv420p"
		self.stream.time_base = Fraction(1, 1000)
		self.stream.codec_context.time_base = Fraction(1, 1000)
		self.first = None
		self.last = 0
		self.frames = 0
		self.start = 0.0

	def write(self, frame, seconds, offset):
		if self.first is None:
			self.first = seconds
			self.start = seconds + offset
		pts = int(round((seconds - self.first) * 1000))
		if self.frames > 0 and pts <= self.last:
			return False
		image = self.reformatter.reformat(frame, width=self.width, height=self.height, format="yuv420p")
		image.pts = pts
		image.time_base = Fraction(1, 1000)
		for packet in self.stream.encode(image):
			self.container.mux(packet)
		self.last = pts
		self.frames += 1
		return self.frames == 1

	def finish(self):
		for packet in self.stream.encode():
			self.container.mux(packet)
		self.container.close()
		if self.frames == 0:
			os.remove(self.partial)
			raise RuntimeError("The webcam delivered no frames while recording.")
		os.replace(self.partial, self.path)

	def abort(self):
		try:
			self.container.close()
		except Exception:
			pass
		if os.path.exists(self.partial):
			os.remove(self.partial)


class Capture:
	def __init__(self, request, folder):
		self.request = request
		self.folder = folder
		self.lock = threading.Lock()
		self.latest = None
		self.wanted = None
		self.stop_requested = False
		self.quit = False
		self.recorder = None
		self.fps = 30.0
		self.offset = None
		self.recorded = 0.0
		self.rate = 0.0

	def run(self):
		container = open_device(self.request["device"], int(self.request["width"]), int(self.request["height"]), int(self.request["fps"]))
		try:
			stream = container.streams.video[0]
			context = stream.codec_context
			self.fps = float(stream.average_rate or stream.guessed_rate or self.request["fps"])
			emit({"type": "ready", "width": context.width, "height": context.height, "fps": self.fps, "codec": context.name, "frames": self.folder})
			threading.Thread(target=self.preview, daemon=True).start()
			fallback = None
			smooth = Smoother()
			for packet in container.demux(stream):
				arrival = time.time()
				for frame in packet.decode():
					if frame.pts is not None:
						seconds = float(frame.pts * stream.time_base)
					else:
						fallback = arrival if fallback is None else fallback
						seconds = arrival - fallback
					lag = arrival - seconds
					self.offset = lag if self.offset is None else min(self.offset, lag)
					seconds = smooth(seconds)
					if smooth.period:
						self.rate = 1.0 / smooth.period
					self.latest = frame
					self.handle(frame, seconds)
				if self.quit:
					break
		finally:
			with self.lock:
				self.close_recorder()
			container.close()

	def handle(self, frame, seconds):
		with self.lock:
			if self.wanted is not None and self.recorder is None:
				path = self.wanted
				self.wanted = None
				try:
					self.recorder = Recorder(path, frame.width, frame.height, int(round(self.fps)))
				except Exception as error:
					emit({"type": "error", "message": "Cannot start recording: " + str(error)})
			if self.recorder is not None:
				try:
					if self.recorder.write(frame, seconds, self.offset):
						emit({"type": "recording", "path": self.recorder.path, "start": self.recorder.start})
					self.recorded = (self.recorder.last / 1000.0) + 1.0 / max(1.0, self.fps)
				except Exception as error:
					self.recorder.abort()
					self.recorder = None
					emit({"type": "error", "message": "Recording failed: " + str(error)})
			if self.stop_requested:
				self.stop_requested = False
				self.close_recorder()

	def close_recorder(self):
		recorder = self.recorder
		self.recorder = None
		self.recorded = 0.0
		if recorder is None:
			return
		try:
			recorder.finish()
			emit({"type": "stopped", "path": recorder.path, "start": recorder.start, "frames": recorder.frames, "duration": recorder.last / 1000.0 + 1.0 / max(1.0, self.fps)})
		except Exception as error:
			recorder.abort()
			emit({"type": "error", "message": "Cannot finish the recording: " + str(error)})

	def preview(self):
		# Preview pictures go through a ring of files: a pipe from Python to the Editor is too slow for images.
		from av.video.reformatter import VideoReformatter
		reformatter = VideoReformatter()
		shown = None
		index = 0
		while not self.quit:
			frame = self.latest
			if frame is None or frame is shown:
				time.sleep(0.005)
				continue
			shown = frame
			started = time.time()
			scale = min(1.0, 640.0 / max(frame.width, frame.height))
			small = reformatter.reformat(frame, width=max(2, int(frame.width * scale)) & ~1, height=max(2, int(frame.height * scale)) & ~1, format="rgb24")
			path = os.path.join(self.folder, "frame-" + str(index % PREVIEW_FILES) + ".jpg")
			index += 1
			try:
				small.to_image().save(path, format="JPEG", quality=80)
				output.latest({"type": "frame", "file": path, "recorded": self.recorded, "rate": round(self.rate, 2)})
			except OSError:
				pass
			time.sleep(max(0.0, 1.0 / 30.0 - (time.time() - started)))


def parse(line):
	start = line.find("{")
	return json.loads(line[start:]) if start >= 0 else {}


def control(capture):
	for line in sys.stdin:
		message = parse(line)
		command = message.get("cmd")
		with capture.lock:
			if command == "record":
				capture.wanted = message["path"]
			elif command == "stop":
				capture.wanted = None
				if capture.recorder is None:
					emit({"type": "cancelled"})
				else:
					capture.stop_requested = True
			elif command == "quit":
				break
	capture.quit = True
	with capture.lock:
		capture.wanted = None
		capture.stop_requested = True


def run():
	global output
	request = parse(sys.stdin.readline())
	if request.get("cmd") == "list":
		emit({"devices": list_devices()})
		return
	folder = tempfile.mkdtemp(prefix="video-motion-webcam-")
	output = Output()
	capture = Capture(request, folder)
	worker = threading.Thread(target=lambda: guard(capture.run, folder), daemon=True)
	worker.start()
	control(capture)
	worker.join(5)
	if worker.is_alive() and capture.lock.acquire(timeout=2):
		try:
			capture.close_recorder()
		finally:
			capture.lock.release()
	finish(0, folder)


def finish(code, folder):
	if output is not None:
		output.drain(3)
	shutil.rmtree(folder, ignore_errors=True)
	os._exit(code)


def guard(action, folder):
	try:
		action()
	except Exception as error:
		emit({"type": "error", "message": str(error), "fatal": True})
		finish(1, folder)


try:
	run()
except Exception as error:
	emit({"type": "error", "message": str(error), "fatal": True})
	if output is not None:
		output.drain(3)
	sys.exit(1)
