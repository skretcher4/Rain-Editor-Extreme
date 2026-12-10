#!/usr/bin/env python3
"""REX first-run authoring asset bootstrap.

Heavy authoring/source assets live beside the editor under Editor/Data/Shared Source.
LOCALAPPDATA is reserved for small REX state/cache/log files. The bootstrap also migrates
the brief 0.3.541/0.3.542 direct Editor/Data layout plus the old generated AppData
checkouts so upgrading does not download several gigabytes a second time.
"""
from __future__ import annotations
from pathlib import Path
import argparse, os, re, shutil, subprocess, sys, time

DATA_URL = "https://github.com/SlimeCubed/Drizzle.Data"
DATA_BRANCH = "community"
SOUNDS_URL = "https://github.com/cookiecaker/Rain-World-Sounds"
SOUNDS_BRANCH = "main"
SOUNDS_SUBDIR = "Ambient Sounds"


def emit(value: float, text: str) -> None:
    value = max(0.0, min(1.0, float(value)))
    print("RVE_ASSET_PROGRESS|%.4f|%s" % (value, str(text).replace("\n", " ")), flush=True)


def run_stream(cmd, cwd=None, progress_base=0.0, progress_span=1.0, parse_build_steps=False, download_label="Drizzle.Data"):
    proc = subprocess.Popen(
        [str(x) for x in cmd], cwd=str(cwd) if cwd else None,
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
        text=True, errors="replace", bufsize=1,
    )
    assert proc.stdout is not None
    last = progress_base
    for raw in proc.stdout:
        line = raw.rstrip("\r\n")
        if line:
            print("RVE_ASSET_LOG|" + line, flush=True)
        if parse_build_steps:
            m = re.search(r"\[RVE_STEP\][^|]*\|(\d+)\|(\d+)\|(.+)$", line)
            if m:
                cur, total, detail = int(m.group(1)), max(1, int(m.group(2))), m.group(3).strip()
                last = progress_base + progress_span * min(1.0, cur / float(total))
                emit(last, detail)
        else:
            hits = re.findall(r"(?:Receiving objects|Resolving deltas|Updating files):\s*(\d+)%", line)
            if hits:
                pct = max(int(x) for x in hits) / 100.0
                last = max(last, progress_base + progress_span * pct)
                emit(last, "Downloading %s (%d%%)" % (download_label, int(pct * 100)))
    rc = proc.wait()
    if rc != 0:
        raise RuntimeError("Command failed (exit %d): %s" % (rc, " ".join(str(x) for x in cmd)))
    return last



def remove_generated_checkout(path: Path) -> None:
    """Best-effort removal with short retries for handles released after Cancel."""
    for _ in range(12):
        if not path.exists():
            return
        shutil.rmtree(path, ignore_errors=True)
        if not path.exists():
            return
        time.sleep(0.10)
    if path.exists():
        raise RuntimeError("Could not remove interrupted generated checkout (a git process may still be releasing files): " + str(path))


def git_head_valid(repo: Path) -> bool:
    """Return True only when an interrupted checkout has a resolvable HEAD."""
    if not (repo / ".git").exists():
        return False
    try:
        cp = subprocess.run(
            ["git", "-C", str(repo), "rev-parse", "--verify", "HEAD"],
            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=15,
        )
        return cp.returncode == 0
    except (OSError, subprocess.SubprocessError):
        return False


def repair_or_remove_checkout(repo: Path, label: str, progress_base: float, progress_span: float) -> bool:
    """Repair a valid checkout; remove an interrupted/invalid generated checkout.

    Returns True when the checkout survived repair, False when it was removed and
    the caller should clone it again.
    """
    if not repo.exists():
        return False
    if not git_head_valid(repo):
        emit(progress_base, "Discarding interrupted %s checkout" % label)
        remove_generated_checkout(repo)
        return False
    emit(progress_base, "Repairing existing %s checkout" % label)
    try:
        run_stream(["git", "-C", repo, "reset", "--hard", "HEAD"],
                   progress_base=progress_base, progress_span=progress_span,
                   download_label=label)
        return True
    except Exception as exc:
        print("RVE_ASSET_LOG|%s repair failed; recloning: %s" % (label, exc), flush=True)
        remove_generated_checkout(repo)
        return False

def renderer_ready(exporter: Path) -> bool:
    proof = exporter / "proof" / "BUILD_PROOF.json"
    if not proof.is_file():
        return False
    drizzle = exporter / "source" / "authoring-core" / "src" / "Drizzle"
    if not drizzle.is_dir():
        return False
    return any(drizzle.rglob("Drizzle.ConsoleApp.dll")) or any(drizzle.rglob("Drizzle.ConsoleApp.exe"))


def safe_remove_empty_parents(path: Path, stop: Path) -> None:
    """Remove only empty generated parent directories; never delete user state."""
    cur = path
    while cur != stop and stop in cur.parents:
        try:
            cur.rmdir()
        except OSError:
            break
        cur = cur.parent


def move_generated_tree(src: Path, dst: Path, label: str) -> bool:
    if not src.exists():
        return False
    # Release archives may contain an empty canonical placeholder directory. Do not let
    # that empty folder block promotion of an existing multi-GB 0.3.541/0.3.542 checkout.
    if dst.exists():
        try:
            if dst.is_dir() and not any(dst.iterdir()):
                dst.rmdir()
            else:
                return False
        except OSError:
            return False
    dst.parent.mkdir(parents=True, exist_ok=True)
    emit(0.025, "Migrating existing %s to canonical Shared Source" % label)
    try:
        shutil.move(str(src), str(dst))
        return True
    except Exception as exc:
        print("RVE_ASSET_LOG|Migration fallback for %s: %s" % (label, exc), flush=True)
        return False


def move_remaining_shared_source(src: Path, dst: Path) -> None:
    """Move every remaining legacy shared-source item into Editor/Data/Shared Source.

    Drizzle.Data and Ambient Sounds are promoted into this same canonical Shared Source root first.
    Anything else under the old generated shared-source root is still heavy authoring/source
    data and must not remain in LOCALAPPDATA. Name collisions are preserved with a
    .legacy-appdata suffix rather than overwriting either copy.
    """
    if not src.is_dir():
        return
    dst.mkdir(parents=True, exist_ok=True)
    emit(0.557, "Migrating remaining Shared Source to Editor/Data")
    for item in list(src.iterdir()):
        target = dst / item.name
        if target.exists():
            base = dst / (item.name + ".legacy-appdata")
            target = base
            n = 2
            while target.exists():
                target = dst / (item.name + ".legacy-appdata-%d" % n)
                n += 1
        try:
            shutil.move(str(item), str(target))
        except Exception as exc:
            print("RVE_ASSET_LOG|Shared Source migration fallback for %s: %s" % (item, exc), flush=True)
    try:
        src.rmdir()
    except OSError:
        pass


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--package-root", required=True)
    args = ap.parse_args()
    package = Path(args.package_root).resolve()
    exporter = package / "Exporter"
    editor = package / "Editor"
    data_root = editor / "Data"
    if not exporter.is_dir():
        raise RuntimeError("Exporter folder not found: " + str(exporter))
    data_root.mkdir(parents=True, exist_ok=True)

    local = Path(os.environ.get("LOCALAPPDATA") or os.environ.get("XDG_CACHE_HOME") or str(Path.home() / ".cache"))
    old_root = local / ("Rain_Editor_" + "EXT" + "REME")
    old_shared = old_root / "shared-source"
    shared_source = data_root / "Shared Source"
    shared_source.mkdir(parents=True, exist_ok=True)
    legacy_data = old_shared / "drizzle-data-community"
    legacy_sounds_repo = old_shared / "rain-world-sounds"
    legacy_sounds_dir = legacy_sounds_repo / SOUNDS_SUBDIR
    # 0.3.541/0.3.542 briefly stored these two directly under Editor/Data. Promote them
    # into the single Shared Source tree instead of leaving two source roots side-by-side.
    direct_data = data_root / "Drizzle.Data"
    direct_sounds = data_root / SOUNDS_SUBDIR

    # One authoritative Drizzle.Data checkout for Editor + Exporter.
    data = shared_source / "Drizzle.Data"
    init = data / "Graphics" / "Init.txt"
    emit(0.01, "Checking editor assets")
    move_generated_tree(direct_data, data, "Drizzle.Data")
    move_generated_tree(legacy_data, data, "Drizzle.Data")

    if not init.is_file():
        if data.exists():
            repair_or_remove_checkout(data, "Drizzle.Data", 0.04, 0.02)
            if data.exists() and not init.is_file():
                emit(0.045, "Drizzle.Data repair incomplete; recloning")
                remove_generated_checkout(data)
        if not data.exists():
            emit(0.05, "Downloading official Drizzle.Data to Editor/Data/Shared Source")
            try:
                run_stream(
                    ["git", "clone", "--progress", "--depth", "1", "--branch", DATA_BRANCH, DATA_URL, str(data)],
                    progress_base=0.05, progress_span=0.29, download_label="Drizzle.Data",
                )
            except Exception:
                # A cancelled/failed clone may leave .git without a valid HEAD. Leave the
                # directory disposable so Retry can always start from a clean checkout.
                if data.exists() and not git_head_valid(data):
                    remove_generated_checkout(data)
                raise
    if not init.is_file():
        raise RuntimeError("Drizzle.Data download finished but Graphics/Init.txt is missing: " + str(init))
    # If both old and new copies existed, the old one is a generated duplicate. Reclaim it.
    if legacy_data.exists() and legacy_data.resolve() != data.resolve():
        emit(0.34, "Removing duplicate legacy Drizzle.Data cache")
        shutil.rmtree(legacy_data, ignore_errors=True)
    emit(0.35, "Drizzle.Data ready")

    # Ambient preview sounds live in the same single Shared Source tree. Do not keep the
    # sparse git repository after the selected folder is hydrated.
    sounds_dir = shared_source / SOUNDS_SUBDIR

    def valid_audio_file(p: Path) -> bool:
        if not p.is_file() or p.suffix.lower() not in (".wav", ".ogg"):
            return False
        try:
            with p.open("rb") as f:
                head = f.read(12)
            if p.suffix.lower() == ".wav":
                return len(head) >= 12 and head[:4] == b"RIFF" and head[8:12] == b"WAVE"
            return head[:4] == b"OggS"
        except OSError:
            return False

    def ambient_ready(path: Path = sounds_dir) -> bool:
        if not path.is_dir():
            return False
        try:
            return any(valid_audio_file(p) for p in path.iterdir())
        except OSError:
            return False

    if not ambient_ready() and direct_sounds.is_dir():
        move_generated_tree(direct_sounds, sounds_dir, "Ambient Sounds")
    if not ambient_ready() and legacy_sounds_dir.is_dir():
        move_generated_tree(legacy_sounds_dir, sounds_dir, "Ambient Sounds")

    if not ambient_ready():
        bootstrap = shared_source / ".rain-world-sounds-bootstrap"
        shutil.rmtree(bootstrap, ignore_errors=True)
        emit(0.37, "Downloading Rain World Ambient Sounds")
        run_stream(
            ["git", "clone", "--progress", "--depth", "1", "--filter=blob:none", "--sparse",
             "--branch", SOUNDS_BRANCH, SOUNDS_URL, str(bootstrap)],
            progress_base=0.37, progress_span=0.10, download_label="Rain World sound index",
        )
        emit(0.48, "Selecting Ambient Sounds only")
        run_stream(["git", "-C", bootstrap, "sparse-checkout", "set", SOUNDS_SUBDIR],
                   progress_base=0.48, progress_span=0.05, download_label="Ambient Sounds")
        run_stream(["git", "-C", bootstrap, "checkout", "HEAD", "--", SOUNDS_SUBDIR],
                   progress_base=0.53, progress_span=0.02, download_label="Ambient Sounds")
        hydrated = bootstrap / SOUNDS_SUBDIR
        if not hydrated.is_dir():
            shutil.rmtree(bootstrap, ignore_errors=True)
            raise RuntimeError("Ambient Sounds directory was not hydrated by sparse checkout")
        if sounds_dir.exists():
            shutil.rmtree(sounds_dir, ignore_errors=True)
        shutil.move(str(hydrated), str(sounds_dir))
        shutil.rmtree(bootstrap, ignore_errors=True)

    if not ambient_ready():
        raise RuntimeError("Rain-World-Sounds checkout finished but Ambient Sounds audio files are missing: " + str(sounds_dir))
    # Reclaim direct 0.3.541/0.3.542 duplicates after the nested authoritative copy is ready.
    if direct_data.exists() and direct_data.resolve() != data.resolve():
        emit(0.552, "Removing duplicate direct Editor/Data Drizzle.Data")
        shutil.rmtree(direct_data, ignore_errors=True)
    if direct_sounds.exists() and direct_sounds.resolve() != sounds_dir.resolve():
        emit(0.553, "Removing duplicate direct Editor/Data Ambient Sounds")
        shutil.rmtree(direct_sounds, ignore_errors=True)

    # Legacy repo is generated/cache data. Once the authoritative folder exists, delete the
    # duplicate checkout so AppData cannot keep several GB of sound assets.
    if legacy_sounds_repo.exists():
        emit(0.555, "Removing duplicate legacy Ambient Sounds checkout")
        shutil.rmtree(legacy_sounds_repo, ignore_errors=True)

    # The old shared-source root may contain more than Drizzle.Data/Sounds. Preserve all of
    # that material, but keep it beside the editor instead of allowing gigabytes to remain
    # in AppData.
    move_remaining_shared_source(old_shared, shared_source)
    try:
        safe_remove_empty_parents(old_shared, old_root)
    except Exception:
        pass
    emit(0.56, "Single Shared Source tree ready")

    if renderer_ready(exporter):
        emit(0.98, "Pinned Drizzle renderer already ready")
    else:
        build = exporter / "tools" / "build_1_0.py"
        if not build.is_file():
            raise RuntimeError("Exporter build script not found: " + str(build))
        emit(0.58, "Preparing pinned Drizzle renderer")
        run_stream(
            [sys.executable, str(build), "--root", str(exporter), "--fresh"], cwd=exporter,
            progress_base=0.58, progress_span=0.40, parse_build_steps=True,
        )
        if not renderer_ready(exporter):
            raise RuntimeError("Drizzle build finished but BUILD_PROOF/ConsoleApp is still missing")

    emit(1.0, "Editor assets ready")
    print("RVE_ASSET_DONE|" + str(data), flush=True)
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as exc:
        print("RVE_ASSET_ERROR|" + str(exc), flush=True)
        raise
