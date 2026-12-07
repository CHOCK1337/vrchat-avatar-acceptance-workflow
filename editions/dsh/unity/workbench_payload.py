"""Locate the pinned DSH payload in a source checkout or an unpacked release."""

from pathlib import PurePosixPath


def is_shared_authoring(name):
    return name in {'Editor/Authoring.meta', 'Tests.meta', 'Tests/Editor.meta'} or name.startswith(
        ('Editor/Authoring/', 'Tests/Editor/'))


def workbench_source(unity_dir, name):
    relative = PurePosixPath(name)
    if relative.is_absolute() or '..' in relative.parts or '\\' in name or ':' in name:
        raise ValueError('INVALID_PACKAGE_PATH: ' + name)
    local = unity_dir / 'AvatarWorkbench'
    source = payload_path(local, relative)
    if source.exists() or not is_shared_authoring(name):
        return source
    shared = unity_dir.parent.parent / 'codex/unity/AvatarWorkbench'
    return payload_path(shared, relative)


def payload_path(root, relative):
    path = (root / relative).resolve()
    if not path.is_relative_to(root.resolve()):
        raise ValueError('UNSAFE_PACKAGE_PATH: ' + relative.as_posix())
    return path
