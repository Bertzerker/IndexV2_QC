"""Exercise the published stdio server against an installed copy of Quake Champions."""
import argparse
import itertools
import json
import math
import struct
import subprocess
import tempfile
import wave
from pathlib import Path


class Client:
    def __init__(self, process):
        self.process = process
        self.ids = itertools.count(1)

    def send(self, message):
        self.process.stdin.write(json.dumps({"jsonrpc": "2.0", **message}) + "\n")
        self.process.stdin.flush()

    def request(self, method, params):
        request_id = next(self.ids)
        self.send({"id": request_id, "method": method, "params": params})
        for line in self.process.stdout:
            response = json.loads(line)
            if response.get("id") == request_id:
                if "error" in response:
                    raise RuntimeError(response["error"])
                return response["result"]
        raise RuntimeError(f"Server closed stdout while handling {method}")

    def call(self, name, *, expect_error=False, **kwargs):
        result = self.request("tools/call", {"name": name, "arguments": kwargs})
        if bool(result.get("isError")) != expect_error:
            raise RuntimeError(f"{name} returned {result}")
        return None if expect_error else result["structuredContent"]


def verify_iqm(path):
    data = path.read_bytes()
    assert data[:16] == b"INTERQUAKEMODEL\0"
    header = struct.unpack_from("<27I", data, 16)
    version, size, _, _, _, meshes, mesh_offset, arrays, vertices, array_offset, faces, face_offset = header[:12]
    assert version == 2 and size == len(data) and min(meshes, vertices, faces) > 0
    for i in range(meshes):
        _, _, vert, num_verts, face, num_faces = struct.unpack_from("<6I", data, mesh_offset + i * 24)
        assert 0 < num_verts <= vertices - vert and 0 < num_faces <= faces - face
    for triangle in struct.iter_unpack("<3I", data[face_offset:face_offset + 12 * faces]):
        assert max(triangle) < vertices
    attributes = {a[0]: a for a in struct.iter_unpack("<5I", data[array_offset:array_offset + 20 * arrays])}
    for kind, dimension in [(0, 3), (1, 2), (2, 3)]:
        _, _, dtype, components, offset = attributes[kind]
        assert dtype == 7 and components == dimension
        values = struct.unpack_from(f"<{vertices * dimension}f", data, offset)
        assert all(math.isfinite(x) for x in values)
    print(f"{path.name}: {meshes} meshes, {vertices} vertices, {faces} triangles, {header[13]} joints")


def exercise(client, encoder, output):
    info = client.request("initialize", {"protocolVersion": "2025-11-25", "capabilities": {},
                                         "clientInfo": {"name": "qc-smoke", "version": "1"}})
    assert "tools" in info["capabilities"]
    client.send({"method": "notifications/initialized"})
    assert {"search_assets", "export_asset"} <= {x["name"] for x in client.request("tools/list", {})["tools"]}

    def search(kind, query="", **kwargs):
        return client.call("search_assets", kind=kind, query=query, **kwargs)

    def export(asset, fmt, destination, **kwargs):
        receipt = client.call("export_asset", id=asset["id"], format=fmt, destination=destination, **kwargs)
        result = Path(receipt["directory"])
        assert result.resolve() == (output / destination).resolve()
        assert receipt["fileCount"] == sum(f.is_file() for f in result.rglob("*"))
        return result

    bank = search("bank", "qk_ambient_awoken.bank")["items"][0]
    page = search("sample", bank_id=bank["id"], limit=1)
    assert page["total"] > 1 and page["nextOffset"] == 1
    sample = page["items"][0]
    assert search("sample", bank_id=bank["id"], limit=1, offset=1)["items"][0]["id"] != sample["id"]
    for fmt in ("wav", "ogg", "mp3"):
        folder = export(sample, fmt, fmt)
        clip, = folder.rglob("*." + fmt)
        subprocess.run([encoder, "-v", "error", "-xerror", "-i", clip, "-f", "null", "-"], check=True)
        if fmt == "wav":
            with wave.open(str(clip), "rb") as wav:
                assert wav.getnframes() > 0 and wav.getframerate() > 0
    assert len(list(export(bank, "wav", "whole-bank").rglob("*.wav"))) == page["total"]
    print(f"{bank['name']}: {page['total']} WAV clips plus one sample decoded in all three formats")

    for kind, name in [("character", "cc_ranger.tpl"), ("weapon", "wpn_shotgun_01_00.tpl")]:
        model = search(kind, name)["items"][0]
        iqm, = export(model, "iqm", kind, textures=False).rglob("*.iqm")
        verify_iqm(iqm)

    for destination in ("../escape", "whole-bank"):
        client.call("export_asset", id=sample["id"], format="wav", destination=destination, expect_error=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("server", type=Path)
    parser.add_argument("game", type=Path)
    args = parser.parse_args()
    server = args.server.resolve()
    with tempfile.TemporaryDirectory(prefix="index-qc-smoke-") as directory:
        output = Path(directory)
        with subprocess.Popen([server, "--game-dir", args.game, "--output-dir", output], stdin=subprocess.PIPE,
                              stdout=subprocess.PIPE, text=True, encoding="utf-8") as process:
            try:
                exercise(Client(process), server.with_name("ffmpeg.exe"), output)
            finally:
                process.stdin.close()
                try:
                    process.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    process.kill()
            if process.returncode:
                raise RuntimeError(f"MCP server exit code {process.returncode}")


if __name__ == "__main__":
    main()
