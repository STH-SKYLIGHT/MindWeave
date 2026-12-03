"""Build clean portable and source archives without copying local user data."""
import hashlib
from pathlib import Path
import re
import xml.etree.ElementTree as ET
from zipfile import ZipFile, ZIP_DEFLATED

ROOT = Path(__file__).resolve().parents[1]
RUNTIME = ['MindWeave.exe', 'MindWeave.ps1', 'D3DCompiler_47_cor3.dll', 'PenImc_cor3.dll',
           'PresentationNative_cor3.dll', 'vcruntime140_cor3.dll', 'wpfgfx_cor3.dll', 'Assets/editorclick.mp3']
NOTICES = ['Microsoft.NET.txt', 'Microsoft.NET-third-party.txt', 'Microsoft.WindowsDesktop.txt']


def source_files():
    files = [ROOT / '.gitignore', ROOT / 'build.ps1']
    for folder in ['Application', 'Tools', 'docs', 'Licenses']:
        for path in (ROOT / folder).rglob('*'):
            if path.is_file() and not {'bin', 'obj', 'Data', '__pycache__'}.intersection(path.relative_to(ROOT).parts) and path.suffix not in {'.pyc', '.tmp'}:
                files.append(path)
    return sorted(files)


def make_zip(destination, files, prefix):
    with ZipFile(destination, 'w', compression=ZIP_DEFLATED, compresslevel=6) as archive:
        for path, name in files:
            archive.write(path, prefix + '/' + name)
    with ZipFile(destination) as archive:
        if archive.testzip() is not None or any('Data' in Path(name).parts for name in archive.namelist()):
            raise RuntimeError('Archive validation failed.')


def main():
    version = ET.parse(ROOT / 'Application/MindWeave.csproj').findtext('.//Version')
    release = ROOT / 'Release'; release.mkdir(exist_ok=True)
    runtime = [(ROOT / 'Build' / name, name) for name in RUNTIME + ['Licenses/' + name for name in NOTICES]]
    source = source_files()
    for path in source:
        if path.suffix in {'.cs', '.json', '.py', '.ps1', '.xml', '.xaml', '.html'}:
            if re.search(r'\b(?:gh[pousr]_[A-Za-z0-9_]{20,}|github_pat_[A-Za-z0-9_]{20,}|sk-[A-Za-z0-9_-]{24,})\b|-----BEGIN (?:RSA |EC |OPENSSH )?PRIVATE KEY-----', path.read_text(encoding='utf-8-sig')):
                raise RuntimeError('Credential-like content found in ' + path.name)
    portable = release / 'MindWeave-win-x64.zip'
    sources = release / f'MindWeave-{version}-source.zip'
    make_zip(portable, runtime, 'MindWeave')
    make_zip(sources, [(path, path.relative_to(ROOT).as_posix()) for path in source], 'MindWeave-source')
    (release / 'SHA256SUMS.txt').write_text(''.join(hashlib.file_digest(path.open('rb'), 'sha256').hexdigest() + '  ' + path.name + '\n' for path in [portable, sources]), encoding='utf-8')
    print(f'MindWeave {version}: {len(runtime)} runtime files, {len(source)} source/site files; no user data.')
    for path in [portable, sources]:
        print(f'{path.name}: {path.stat().st_size / 1024 / 1024:.2f} MiB')


if __name__ == '__main__':
    main()
