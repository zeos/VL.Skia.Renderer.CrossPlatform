"""Zips a folder for macOS with Unix permissions (0755 for executables), so Finder keeps the executable bits."""
import os, sys, zipfile, time
src, zip_path, *executables = sys.argv[1:]
root = os.path.basename(os.path.normpath(src))
with zipfile.ZipFile(zip_path, 'w', zipfile.ZIP_DEFLATED) as z:
    for folder, _, files in os.walk(src):
        for name in sorted(files):
            path = os.path.join(folder, name)
            arc = root + '/' + os.path.relpath(path, src).replace(os.sep, '/')
            info = zipfile.ZipInfo(arc, time.localtime(os.path.getmtime(path))[:6])
            info.create_system = 3
            executable = name in executables or name.endswith(('.command', '.dylib', '.sh'))
            info.external_attr = ((0o100755 if executable else 0o100644) << 16)
            info.compress_type = zipfile.ZIP_DEFLATED
            with open(path, 'rb') as f:
                z.writestr(info, f.read())
print('zipped', zip_path)
