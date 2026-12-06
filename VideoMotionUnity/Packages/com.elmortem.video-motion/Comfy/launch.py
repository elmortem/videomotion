import os
import sys
import runpy

core, managed = sys.argv[1:3]
os.environ["VIDEO_MOTION_HOME"] = os.path.realpath(managed)
worker_log = open(os.path.join(managed, "worker.log"), "a", encoding="utf-8", buffering=1)
sys.stdout = worker_log
sys.stderr = worker_log
sys.path.insert(0, os.path.join(managed, "python-libs"))
sys.path.insert(0, core)
sys.argv = [os.path.join(core, "main.py")] + sys.argv[3:]
os.chdir(core)
runpy.run_path(sys.argv[0], run_name="__main__")
