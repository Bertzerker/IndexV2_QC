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


def verify_iqm(path, clip, locator_only=False, hierarchical=True, expected_joint=None):
    data = path.read_bytes()
    assert data[:16] == b"INTERQUAKEMODEL\0"
    header = struct.unpack_from("<27I", data, 16)
    version, size, _, _, _, meshes, mesh_offset, arrays, vertices, array_offset, faces, face_offset = header[:12]
    assert version == 2 and size == len(data)
    if locator_only:
        assert meshes == vertices == faces == arrays == header[22] == 0
    else:
        assert min(meshes, vertices, faces) > 0
    for i in range(meshes):
        _, _, vert, num_verts, face, num_faces = struct.unpack_from("<6I", data, mesh_offset + i * 24)
        assert 0 < num_verts <= vertices - vert and 0 < num_faces <= faces - face
    for triangle in struct.iter_unpack("<3I", data[face_offset:face_offset + 12 * faces]):
        assert max(triangle) < vertices
    attributes = {a[0]: a for a in struct.iter_unpack("<5I", data[array_offset:array_offset + 20 * arrays])}
    for kind, dimension in ([] if locator_only else [(0, 3), (1, 2), (2, 3)]):
        _, _, dtype, components, offset = attributes[kind]
        assert dtype == 7 and components == dimension
        values = struct.unpack_from(f"<{vertices * dimension}f", data, offset)
        assert all(math.isfinite(x) for x in values)
    joints, joint_offset, poses, pose_offset, animations, anim_offset, frames, channels, frame_offset = header[13:22]
    assert joints == poses and joints > 0 and animations == 1 and frames > 1 and channels > 0
    _, first_frame, count, rate, _ = struct.unpack_from("<3IfI", data, anim_offset)
    assert first_frame == 0 and frames == count and math.isfinite(rate) and rate > 0
    assert abs((frames - 1) / rate - clip["duration"]) < 1 / rate
    parents = [struct.unpack_from("<i", data, joint_offset + j * 48 + 4)[0] for j in range(joints)]
    assert -1 in parents
    if hierarchical:
        assert any(p >= 0 for p in parents)
    stored_channels = 0
    moving_joints = set()
    for j, parent in enumerate(parents):
        assert -1 <= parent < j
        pose_parent, mask = struct.unpack_from("<iI", data, pose_offset + j * 88)
        assert parent == pose_parent and mask < 1 << 10
        if mask:
            relative, = struct.unpack_from("<I", data, joint_offset + j * 48)
            start = header[4] + relative
            moving_joints.add(data[start:data.index(0, start)].decode())
        stored_channels += mask.bit_count()
    if expected_joint:
        assert expected_joint in moving_joints
    assert stored_channels == channels
    frame_bytes = 2 * channels
    assert frame_offset + frames * frame_bytes <= len(data)
    first = data[frame_offset:frame_offset + frame_bytes]
    assert any(data[pos:pos + frame_bytes] != first
               for pos in range(frame_offset + frame_bytes, frame_offset + frames * frame_bytes, frame_bytes))
    print(f"{path.name}: {meshes} meshes, {vertices} vertices, {faces} triangles, {joints} joints, {frames} frames")
    if path.stem == "scripting__lootbox_cam_tpl":
        assert frames == 2 and abs(rate - 30) < 0.01
    if path.stem == "sfx__scrag_anim_act_03_tpl":
        # Decode an actual compressed source pose after both QC and IQM quantization.
        cursor = frame_offset + 90 * frame_bytes
        assert frames == 181 and rate == 15
        for j in range(joints):
            name_offset, = struct.unpack_from("<I", data, joint_offset + j * 48)
            name_start = header[4] + name_offset
            name = data[name_start:data.index(0, name_start)].decode()
            _, mask, *coefficients = struct.unpack_from("<iI20f", data, pose_offset + j * 88)
            local = coefficients[:10]
            for k in range(10):
                if mask & (1 << k):
                    sample, = struct.unpack_from("<H", data, cursor)
                    cursor += 2
                    local[k] += sample * coefficients[10+k]
            if name == "creature_loc_01":
                expected = (-83.11596539, -144.6066066, 52.4255961)  # QC axes in Quake order.
                assert parents[j] >= 0 and all(abs(x - 32*y) < 0.1 for x, y in zip(local[:3], expected))
                break
        else:
            raise AssertionError("Scrag locator missing from animation-only IQM")


def exercise(client, encoder, output):
    info = client.request("initialize", {"protocolVersion": "2025-11-25", "capabilities": {},
                                         "clientInfo": {"name": "qc-smoke", "version": "1"}})
    assert "tools" in info["capabilities"]
    client.send({"method": "notifications/initialized"})
    assert {"search_assets", "export_asset", "list_animation_clips"} <= {x["name"] for x in client.request("tools/list", {})["tools"]}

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

    # This later subsound exercises the decoder seek path used by large character banks.
    jump_sound = search("sample", "desktop/qk_characters.bank ranger_merged_jump_mp_03", limit=1)["items"][0]
    clip_path, = export(jump_sound, "wav", "ranger-jump-sound").rglob("*.wav")
    with wave.open(str(clip_path), "rb") as wav:
        assert wav.getnframes() > 0 and any(wav.readframes(wav.getnframes()))

    def game_data(kind, query, destination):
        asset = search(kind, query, limit=1)["items"][0]
        document, = export(asset, "json", destination).rglob("*.json")
        return json.loads(document.read_text(encoding="utf-8"))

    awoken = game_data("navigation", "awoken", "awoken-mesh")
    mesh = awoken["mesh"]
    assert len(mesh["vertices"]) > 0 and len(mesh["faces"]) > 1 and awoken["links"]
    neighbors = 0
    for face_id, face in enumerate(mesh["faces"]):
        start, length = face["firstEdge"], face["edgeCount"]
        polygon = mesh["edges"][start:start + length]
        assert len(polygon) == length and length >= 3
        for i, edge in enumerate(polygon):
            assert edge["endVertex"] == polygon[(i + 1) % length]["startVertex"]
            assert 0 <= edge["startVertex"] < len(mesh["vertices"])
            if edge["oppositeEdge"] >= 0:
                reverse = mesh["edges"][edge["oppositeEdge"]]
                assert reverse["oppositeEdge"] == start + i and reverse["oppositeFace"] == face_id
                neighbors += 1
    assert neighbors > 0
    portal = game_data("nav_link", "awoken teleporter0", "awoken-portal")["link"]
    assert portal in awoken["links"] and portal["movementType"] == "NAV_LINK_TELEPORTER"
    assert portal["isEnabledAtoB"] is True and portal["isEnabledBtoA"] is False
    assert portal["edgeA1"]["world"] != portal["edgeB1"]["world"]
    easy = game_data("bot_profile", "easy.json", "easy")["data"]
    assert easy["senseSettings"]["fovAngle"] > 0 and easy["weaponSettings"]["ShotGun"]["type"] == "SHOTGUN"
    selection = game_data("bot_logic", "weapon_selection", "bot-weapons")["data"]
    assert selection["weaponSelectionSettings"]["ShotGun"]["ranges"]["maxRange"] > 0
    preset = game_data("game_mode", "presets instagib.json", "instagib")
    assert preset["name"] == "INSTAGIB" and len(preset["data"]) > 2
    print(f"Awoken: {len(mesh['faces'])} polygons, {neighbors // 2} neighbor pairs, {len(awoken['links'])} traversal links")

    for kind, name, query in [("character", "cc_ranger.tpl", "RANGER_JUMP_FORWARD"),
                              ("character", "mm_athena.tpl", "ATHENA_APPEAR .uca"),
                              ("weapon", "wpn_shotgun_01_00.tpl", "tpl:shoot"),
                              ("model", "sfx__scrag_anim_act_03_tpl.tpl", "tpl:anim"),
                              ("model", "sfx__actor_left_obelisk_zone_tpl.tpl", "tpl:anim"),
                              ("model", "sfx_obelisk_map__stone_010_tpl.tpl", "stone"),
                              ("model", "sky__lightn04_tpl.tpl", "lightning"),
                              ("model", "scripting__lootbox_cam_tpl.tpl", "backpack_reset_cam"),
                              ("model", "sky__himmel_lb_01_tpl.tpl", "Timeline")]:
        # Tower's variant combines repeated node names with a sheared static mesh.
        terms = f"{name} tower_of_koth.pak" if name == "sky__himmel_lb_01_tpl.tpl" else name
        model = next(hit for hit in search(kind, terms)["items"] if Path(hit["name"]).name == name)
        clip = client.call("list_animation_clips", model_id=model["id"], query=query, limit=1)["items"][0]
        iqm, = export(model, "iqm", Path(name).stem, textures=False, clip_id=clip["id"]).rglob("*.iqm")
        locator = name in ("sfx__scrag_anim_act_03_tpl.tpl","scripting__lootbox_cam_tpl.tpl")
        expected = {"sfx_obelisk_map__stone_010_tpl.tpl": "sfx_source_pt", "sky__lightn04_tpl.tpl": "anim_04"}.get(name)
        verify_iqm(iqm, clip, locator_only=locator, hierarchical=kind != "model" or locator, expected_joint=expected)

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
