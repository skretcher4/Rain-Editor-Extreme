#!/usr/bin/env python3
"""Prepare the persistent PreviewServer Data root using the proven v2 contract.

Critical compatibility rule: if Exporter/cache/runtime-data-template-v2 is already
structurally complete, reuse it exactly as-is. Older working REX/RVE builds created
that tree with a different metadata schema; metadata mismatch must NEVER delete a
working cache.
"""
from pathlib import Path
import argparse
import json
import os
import shutil
import subprocess

from run_capture import (
    _ensure_official_drizzle_data,
    _make_dir_link,
    _remove_runtime_tree,
    _copy_tree_without_git,
    file_lock,
)

SCHEMA = 'RVE.RuntimeDataTemplate/2'


def _complete(template: Path) -> bool:
    required = (
        template / 'Cast',
        template / 'Graphics',
        template / 'Levels',
        template / 'Graphics' / 'Init.txt',
        template / 'Graphics' / 'shortCutTile.png',
    )
    return all(p.exists() for p in required)


def _git_head(repo: Path) -> str:
    try:
        cp = subprocess.run(['git','-C',str(repo),'rev-parse','HEAD'],
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                            text=True, errors='replace', timeout=20)
        return (cp.stdout or '').strip() if cp.returncode == 0 else ''
    except Exception:
        return ''


def _safe_remove(path: Path):
    if not (path.exists() or path.is_symlink()):
        return
    try:
        _remove_runtime_tree(path)
        return
    except Exception:
        pass
    try:
        if path.is_dir() and not path.is_symlink():
            shutil.rmtree(path, ignore_errors=False)
        else:
            path.unlink(missing_ok=True)
    except Exception:
        pass


def _rebuild_v2(root: Path, template: Path):
    authoring_core = root / 'source' / 'authoring-core'
    cast_src = authoring_core / 'assets' / 'drizzle-cast'
    if not cast_src.is_dir():
        raise RuntimeError('authoring-core drizzle cast missing: ' + str(cast_src))

    data_repo, data_head = _ensure_official_drizzle_data(root)
    _safe_remove(template)
    template.mkdir(parents=True, exist_ok=True)

    linked = 0
    copied = 0
    for child in data_repo.iterdir():
        if child.name == '.git' or child.name.lower() in ('cast', 'levels', 'leveleditorprojects'):
            continue
        target = template / child.name
        if child.is_dir():
            if _make_dir_link(child, target):
                linked += 1
            else:
                _copy_tree_without_git(child, target)
                copied += 1
        elif child.is_file():
            try:
                os.link(child, target)
            except OSError:
                shutil.copy2(child, target)

    (template / 'Levels').mkdir(exist_ok=True)
    if _make_dir_link(cast_src, template / 'Cast'):
        linked += 1
    else:
        _copy_tree_without_git(cast_src, template / 'Cast')
        copied += 1

    meta = {
        'schema': SCHEMA,
        'drizzle_data_head': str(data_head or ''),
        # informational only; NEVER used to invalidate a structurally-good v2 cache
        'authoring_core_head': _git_head(authoring_core),
    }
    (template / 'RVE_TEMPLATE.json').write_text(
        json.dumps(meta, sort_keys=True, separators=(',', ':')),
        encoding='utf-8')
    print('RUNTIME DATA TEMPLATE V2 REBUILT: directory-links=', linked,
          'fallback-copies=', copied, flush=True)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--root', default=str(Path(__file__).resolve().parents[1]))
    ap.add_argument('--force-rebuild', action='store_true')
    args = ap.parse_args()
    root = Path(args.root).resolve()
    template = root / 'cache' / 'runtime-data-template-v2'
    lock = root / 'cache' / 'runtime-data-template-v2.lock'

    # LevelEditorProjects belongs to Drizzle's editor workspace, not runtime rendering.
    # Older REX caches mirrored it (often several GB). Remove only that obsolete child
    # while preserving the otherwise proven v2 PreviewServer cache.
    legacy_projects = template / 'LevelEditorProjects'
    if legacy_projects.exists() or legacy_projects.is_symlink():
        _safe_remove(legacy_projects)
        print('RUNTIME DATA TEMPLATE V2 REMOVED EDITOR-ONLY LevelEditorProjects', flush=True)

    # This is the behavior the known-good PreviewServer depended on: a complete v2
    # cache wins, regardless of which historical metadata keys produced it.
    if not args.force_rebuild and _complete(template):
        print('RUNTIME DATA TEMPLATE V2 PROVEN CACHE HIT', flush=True)
        print(str(template), flush=True)
        return 0

    with file_lock(lock, timeout=1800):
        if not args.force_rebuild and _complete(template):
            print('RUNTIME DATA TEMPLATE V2 PROVEN CACHE HIT', flush=True)
        else:
            _rebuild_v2(root, template)

        if not _complete(template):
            required = [template/'Cast', template/'Graphics', template/'Levels',
                        template/'Graphics'/'Init.txt', template/'Graphics'/'shortCutTile.png']
            missing = [str(p) for p in required if not p.exists()]
            raise RuntimeError('persistent v2 template incomplete: ' + repr(missing))

    print(str(template), flush=True)
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
