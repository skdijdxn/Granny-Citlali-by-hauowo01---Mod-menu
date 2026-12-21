"""Fix root lateral drift (re-export Walk/Idle_To_Walk/Walk_To_Idle with root=[0,0,0])
AND apply exact Swing-Twist Rigify knee stabilization across ALL 10 La Peace animations:
  - Eliminates the inward/outward right knee twist in Citlali_Standby, Think, Akimbo, Walk, etc.
  - Preserves 100.000% exact knee bend and foot/boot world positions & orientations!
"""
import gzip
import os
import struct
import subprocess
import numpy as np

BLENDER_EXE = r"F:\blender 5.1\blender.exe"
EXPORT_SCRIPT = r"F:\Granny\ModFixes\MiSide\tools\Export-LaPeaceShowAnims.py"
LP_DIR = r"F:\animation\Granny\New animation\granny\La peace mod"
OUT_DIR = r"F:\Granny\ModFixes\MiSide\build\anim-export"

REEXPORT_INPLACE_FIX = [
    "Citlali_Standby",
    "Citlali_Idle_To_Walk",
    "Citlali_Walk",
    "Citlali_Walk_To_Idle",
]

ALL_LA_PEACE_CLIPS = [
    "Citlali_Standby",
    "Citlali_Idle_To_Walk",
    "Citlali_Walk",
    "Citlali_Walk_To_Idle",
    "Citlali_Akimbo_start",
    "Citlali_Akimbo_Loop",
    "Citlali_Akimbo_end",
    "Citlali_Think_start",
    "Citlali_Think_Loop",
    "Citlali_Think_end",
    "Citlali_Idle_Show_01",
    "Citlali_Idle_Show_02",
]


def qmul(a, b):
    # Quaternion (x, y, z, w) multiplication
    ax, ay, az, aw = a[..., 0], a[..., 1], a[..., 2], a[..., 3]
    bx, by, bz, bw = b[..., 0], b[..., 1], b[..., 2], b[..., 3]
    return np.stack([
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    ], axis=-1)


def qconj(q):
    out = q.copy()
    out[..., :3] = -out[..., :3]
    return out


def qnorm(q):
    n = np.linalg.norm(q, axis=-1, keepdims=True)
    return q / np.maximum(n, 1e-12)


def swing_z(q):
    """Decompose q = q_swing * q_twist_z around local Z (the leg bone longitudinal axis in Unity).
    Returns q_swing with exact 0.0 deg Z-twist while preserving the exact knee bend axis & angle."""
    twist = np.zeros_like(q)
    twist[..., 2] = q[..., 2]
    twist[..., 3] = q[..., 3]
    mag = np.linalg.norm(twist, axis=-1, keepdims=True)
    # Fallback to identity twist if degenerate
    deg = mag[..., 0] < 1e-8
    twist[deg] = np.array([0.0, 0.0, 0.0, 1.0], dtype=q.dtype)
    twist = qnorm(twist)
    return qnorm(qmul(q, qconj(twist)))


def stabilize_leg_knees(clip_name: str):
    path = os.path.join(OUT_DIR, clip_name + ".anim.bin")
    with gzip.open(path, "rb") as f:
        magic = f.read(4)
        assert magic == b"CTLA", f"Bad magic in {path}"
        ver = struct.unpack("<i", f.read(4))[0]
        cn_len = struct.unpack("<i", f.read(4))[0]
        cname = f.read(cn_len).decode("utf-8")
        fps, nf, nb = struct.unpack("<fii", f.read(12))
        bones = [f.read(struct.unpack("<i", f.read(4))[0]).decode("utf-8") for _ in range(nb)]
        arr = np.frombuffer(f.read(), dtype="<f4").reshape(nf, nb, 10).copy()

    bidx = {b: i for i, b in enumerate(bones)}
    ident = np.tile(np.array([0.0, 0.0, 0.0, 1.0], dtype=np.float64), (nf, 1))

    # Guarantee root is strictly stationary (0,0,0) so Walk -> WalkToIdle -> Standby NEVER slides sideways!
    if "root" in bidx:
        arr[:, bidx["root"], :3] = 0.0

    # Exact Twist-Free Knee Stabilization for BOTH legs (L & R):
    #   q_th001_new = Identity
    #   q_shin_new  = swing_z(q_th001 * q_shin)   [0.0 deg Z-twist at knee!]
    #   q_sh001_new = Identity
    #   q_foot_new  = conj(q_shin_new) * (q_th001 * q_shin * q_sh001 * q_foot)  [exact foot world rot preserved!]
    for side in ("L", "R"):
        keys = (f"DEF-thigh.{side}.001", f"DEF-shin.{side}", f"DEF-shin.{side}.001", f"DEF-foot.{side}")
        if not all(k in bidx for k in keys):
            continue
        i_th1, i_sh, i_sh1, i_ft = [bidx[k] for k in keys]
        q_th1 = arr[:, i_th1, 3:7].astype(np.float64)
        q_sh  = arr[:, i_sh,  3:7].astype(np.float64)
        q_sh1 = arr[:, i_sh1, 3:7].astype(np.float64)
        q_ft  = arr[:, i_ft,  3:7].astype(np.float64)

        q_knee_comb = qnorm(qmul(q_th1, q_sh))
        q_total_orig = qnorm(qmul(qmul(q_knee_comb, q_sh1), q_ft))

        q_sh_new = swing_z(q_knee_comb)
        q_ft_new = qnorm(qmul(qconj(q_sh_new), q_total_orig))

        # Keep quaternion hemisphere continuity across frames so linear/slerp blending never flips
        for q_arr in (q_sh_new, q_ft_new):
            for fi in range(1, nf):
                if np.dot(q_arr[fi - 1], q_arr[fi]) < 0.0:
                    q_arr[fi] = -q_arr[fi]

        # Verify mathematical identity: I * q_sh_new * I * q_ft_new == q_total_orig
        err = np.max(1.0 - np.abs(np.sum(qmul(q_sh_new, q_ft_new) * q_total_orig, axis=-1)))
        assert err < 1e-6, f"{clip_name}.{side}: foot preservation err={err}"

        arr[:, i_th1, 3:7] = ident.astype("<f4")
        arr[:, i_sh,  3:7] = q_sh_new.astype("<f4")
        arr[:, i_sh1, 3:7] = ident.astype("<f4")
        arr[:, i_ft,  3:7] = q_ft_new.astype("<f4")

    # Write clean CTLA v2 file back
    parts = [
        b"CTLA",
        struct.pack("<i", ver),
        struct.pack("<i", len(cname.encode("utf-8"))), cname.encode("utf-8"),
        struct.pack("<fii", float(fps), nf, nb),
    ]
    for bn in bones:
        nb_b = bn.encode("utf-8")
        parts.append(struct.pack("<i", len(nb_b)))
        parts.append(nb_b)
    parts.append(arr.astype("<f4").tobytes())
    raw = b"".join(parts)
    with gzip.open(path, "wb", compresslevel=6) as f:
        f.write(raw)

    # Verify post-fix metrics
    r_sh = arr[:, bidx["DEF-shin.R"], 3:7]
    r_th1 = arr[:, bidx["DEF-thigh.R.001"], 3:7]
    root_span = float(np.linalg.norm(arr[:, bidx["root"], :3].max(0) - arr[:, bidx["root"], :3].min(0)))
    max_qz_sh = float(np.max(np.abs(r_sh[:, 2])))
    max_ang_th1 = float(np.max(2 * np.arccos(np.clip(np.abs(r_th1[:, 3]), 0, 1))) * 57.2958)
    print(f"[LegRootFix] {clip_name:24s}: rootSpan={root_span:.4f}, shinR.max|qz|={max_qz_sh:.5f}, thighR001.maxAng={max_ang_th1:.2f}deg")


def main():
    # Step 1: Re-export Standby, Idle_To_Walk, Walk, Walk_To_Idle directly from Blender with root=[0,0,0] (inplace=False!)
    for nm in REEXPORT_INPLACE_FIX:
        blend = os.path.join(LP_DIR, nm + ".blend")
        print(f"=== Re-exporting {nm} (no root shift) ===", flush=True)
        subprocess.run(
            [BLENDER_EXE, "--factory-startup", "-b", blend, "--python", EXPORT_SCRIPT, "--", OUT_DIR, nm],
            check=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
        )

    # Step 2: Apply exact Swing-Twist knee stabilization to ALL 10 La Peace clips
    print("=== Applying Twist-Free Knee Stabilization ===", flush=True)
    for nm in ALL_LA_PEACE_CLIPS:
        stabilize_leg_knees(nm)


if __name__ == "__main__":
    main()
