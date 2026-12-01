"""3.6.1 DEF-04 (development only): list the words in a Tesseract pack's LSTM word dictionary.

The packs TRT already ships (tessdata, Apache License 2.0, word lists built by the Tesseract project from general
web text) are the source of the language profiles: no fixture text is read. Usage:
    python -I tools/langprofile_extract.py <pack.traineddata> <out.txt>
"""
import math
import struct
import sys

LSTM_SYSTEM_DAWG, LSTM_UNICHARSET = 19, 21
MARKER, BACKWARD, WORD_END = 1, 2, 4


def components(data):
    count = struct.unpack_from("<i", data, 0)[0]
    offsets = struct.unpack_from(f"<{count}q", data, 4)
    present = sorted(o for o in offsets if o >= 0) + [len(data)]
    out = {}
    for i, o in enumerate(offsets):
        if o >= 0:
            out[i] = data[o:present[present.index(o) + 1]]
    return out


def unichars(blob):
    lines = blob.decode("utf-8").split("\n")
    n = int(lines[0])
    chars = []
    for line in lines[1:n + 1]:
        token = line.split(" ")[0]
        chars.append(" " if token == "NULL" else token)
    return chars


def words(dawg, chars):
    magic, size, edges = struct.unpack_from("<hii", dawg, 0)
    assert magic == 42, magic
    record = struct.unpack_from(f"<{edges}Q", dawg, 10)
    flag_bit = math.ceil(math.log2(size))
    letter_mask = (1 << flag_bit) - 1
    next_bit = flag_bit + 3
    found = []
    stack = [(0, "")]
    while stack:
        node, prefix = stack.pop()
        i = node
        while i < edges:
            e = record[i]
            flags = (e >> flag_bit) & 7
            if flags & BACKWARD:
                break
            letter = chars[e & letter_mask]
            nxt = e >> next_bit
            if flags & WORD_END:
                found.append(prefix + letter)
            if nxt:
                stack.append((nxt, prefix + letter))
            if flags & MARKER:
                break
            i += 1
    return found


def main(path, out):
    parts = components(open(path, "rb").read())
    chars = unichars(parts[LSTM_UNICHARSET])
    listed = words(parts[LSTM_SYSTEM_DAWG], chars)
    with open(out, "w", encoding="utf-8") as f:
        f.write("\n".join(listed))
    print(path, len(listed), "words")


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
