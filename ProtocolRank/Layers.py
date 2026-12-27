"""Read active covenant stacks on the solo client's top bar."""
from functools import lru_cache
from pathlib import Path

import cv2
import numpy as np


@lru_cache(maxsize=1)
def recognizer():
    import onnxruntime as ort
    import agent
    data = Path(agent.__file__).resolve().parent.parent / "resource/base/model/ocr"
    options = ort.SessionOptions()
    options.intra_op_num_threads = 1
    model = ort.InferenceSession(str(data / "rec.onnx"), options, providers=["CPUExecutionProvider"])
    chars = [""] + (data / "keys.txt").read_text(encoding="utf8").splitlines() + [" "]
    if len(chars) != model.get_outputs()[0].shape[-1]:
        raise ValueError("词典与 OCR 不匹配")
    return model, chars


def read_text(crop):
    model, chars = recognizer()
    patch = cv2.resize(crop, (round(crop.shape[1]*48/crop.shape[0]),48), interpolation=cv2.INTER_CUBIC)
    pixels = (patch.transpose(2,0,1).astype(np.float32)-127.5) / 127.5
    logits = model.run(None, {model.get_inputs()[0].name: pixels[None]})[0][0]
    ids = logits.argmax(-1)
    keep = [i for i, ch in enumerate(ids) if ch and (not i or ch != ids[i-1])]
    if not keep or min(logits[i,ids[i]] for i in keep) < .84:
        return ""
    return "".join(chars[ids[i]] for i in keep)


def centers(frame):
    # Number of icons, and therefore their x offsets, changes with the lineup.
    # Use only fully visible, bright cyan medallions. Inactive ones are grey.
    b,g,r = frame[65:99,310:950].astype(np.int16).transpose(2,0,1)
    mask = ((b>110) & (g>165) & (g-r>98) & (b-r>86)).astype(np.uint8)
    groups = cv2.morphologyEx(mask,cv2.MORPH_CLOSE,np.ones((3,9),np.uint8))
    stats = cv2.connectedComponentsWithStats(groups)[2]
    return [310+x+w//2 for x,y,w,h,n in stats[1:].tolist() if 43<=w<=55 and h>=27 and n>450]


def read_layers(frame, names):
    result = {}
    for x in centers(frame):
        digits = frame[100:116,x-16:x+16]
        if np.count_nonzero(digits.min(axis=-1)>150)<15:
            continue
        value = read_text(digits)
        if not (value.isascii() and value.isdecimal() and 0<int(value)<=999):
            continue
        name = read_text(frame[115:133,x-37:x+37])
        if name in names and name != "绝技":
            result[name] = int(value)
    return result


def configure():
    from agent.vision import StrongholdVision
    original = StrongholdVision.read_covenant_bar
    def solo_bar(self,context,image,*,k=1.0):
        if image is not None and image.shape[:2]==(720,1280):
            return read_layers(image, self.core_covenants+self.additional_covenants)
        return original(self,context,image,k=k)
    StrongholdVision.read_covenant_bar = solo_bar
