# Builds the on-device item detector for the live item camera (v0.13.15).
# YOLO-World (open vocabulary) with Tarahum's list of donated items baked in, exported to Core ML with NMS,
# so Apple Vision returns ready boxes + labels ~20-30 times a second on the iPhone, offline.
# Model: Ultralytics YOLOv8s-worldv2 (AGPL-3.0). Run by .github/workflows/item-model.yml on a Mac.
from pathlib import Path
from ultralytics import YOLOWorld

vocab = [l.strip() for l in Path(__file__).with_name("vocab.txt").read_text().splitlines() if l.strip()]
model = YOLOWorld("yolov8m-worldv2.pt")   # medium: noticeably more accurate, still real-time on the Neural Engine
model.set_classes(vocab)
# portrait 3:4 like the iPhone camera frame (height 640, width 480): items are not squashed
out = model.export(format="coreml", nms=True, imgsz=[640, 480], half=True)
print("exported", out)
