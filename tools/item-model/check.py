# Quick check of the exported detector on sample photos (prints what it finds), run in the iPhone build on a Mac.
import sys, glob, numpy as np, coremltools as ct
from PIL import Image
pkg = sys.argv[1]
m = ct.models.MLModel(pkg)
spec = m.get_spec()
inp = spec.description.input[0]
W, H = inp.type.imageType.width, inp.type.imageType.height
names = None
try:
    names = list(spec.pipeline.models[-1].nonMaximumSuppression.stringClassLabels.vector)
except Exception:
    pass
print("input", W, "x", H, "classes", len(names or []))
for f in sorted(glob.glob(sys.argv[2] + "/*.jpg")):
    im = Image.open(f).convert("RGB").resize((W, H))
    out = m.predict({inp.name: im, "iouThreshold": 0.45, "confidenceThreshold": 0.15})
    conf, box = np.array(out["confidence"]), np.array(out["coordinates"])
    found = []
    for c, b in zip(conf, box):
        k = int(c.argmax()); found.append((float(c[k]), names[k] if names else k, [round(float(x), 2) for x in b]))
    found.sort(key=lambda x: -x[0])
    print(f.split("/")[-1], " | ".join(f"{n} {s:.2f}" for s, n, _ in found[:10]))
