r"""Makes DoomTubed's release files in dist\ from the Release build. It uploads nothing.

    dotnet build -c Release
    python release.py --repo OWNER/NAME      the GitHub repository the release will be on

  dist\LionHeartChip-DoomTubed-<version>.zip     attach this to a GitHub release tagged <version>
  dist\lionheartchip.doomtubed.json              the entry for github.com/TimBuckrue/RETUBED-Mods (mods\<ID>.json),
  dist\SUBMIT.txt                                the same values, for that repository's "Submit a mod" form
Without --repo it makes the zip only. The zip changes with --repo (the manifest names the repository, so RETUBED can
offer updates from it): run it with the final repository before uploading, and upload exactly that file.
"""
import argparse, hashlib, json, os, re, zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
GUID, NAME, AUTHOR = 'lionheartchip.doomtubed', 'DoomTubed', 'LionHeartChip'
TUBEKIT, RETUBED, BUILDS = '1.0.0', '0.2.20', ['v200599']   # oldest TubeKit, oldest RETUBED, game builds tested

INSTALL = 'Put DOOM.WAD or DOOM2.WAD in recompdata\\mods\\BepInEx\\config\\DoomTubed and restart the game.\n'


def text(name):
    return open(os.path.join(HERE, name), encoding='utf-8').read().replace('\r\n', '\n').replace('\n', '\r\n').encode()


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--repo', help='OWNER/NAME on GitHub')
    ap.add_argument('--license', default='GPL-3.0', help='as the list shows it, such as GPL-3.0')
    ap.add_argument('--out', default=os.path.join(HERE, 'dist'))
    a = ap.parse_args()
    if a.repo and not re.match(r'^[A-Za-z0-9-]+/[A-Za-z0-9_.-]+$', a.repo):
        raise SystemExit('--repo is OWNER/NAME')
    src = open(os.path.join(HERE, 'Plugin.cs'), encoding='utf-8-sig').read()
    version = re.search(r'const string Version = "(\d+\.\d+\.\d+)"', src).group(1)
    info = open(os.path.join(HERE, 'AssemblyInfo.cs'), encoding='utf-8-sig').read()
    description = re.search(r'AssemblyDescription\("([^"]+)"\)', info).group(1)
    assert len(description) <= 200, 'the description is over 200 characters'
    dll = open(os.path.join(HERE, 'bin', 'Release', 'DoomTubed.dll'), 'rb').read()
    if version.encode('utf-16le') not in dll:
        raise SystemExit('The Release build is not version ' + version + '. Build it first.')
    if re.search(rb'(?i)[a-z]:\\[ -~]*\.pdb', dll):
        raise SystemExit('The DLL holds a folder name of this PC.')
    man = {'name': NAME, 'version_number': version, 'description': description,
           'website_url': 'https://github.com/' + a.repo if a.repo else '',
           'dependencies': ['H3VR2-TubeKit-' + TUBEKIT], 'retubed': RETUBED}
    if a.repo:
        man['github'] = a.repo
    os.makedirs(a.out, exist_ok=True)
    file = f'{AUTHOR}-{NAME}-{version}.zip'
    path = os.path.join(a.out, file)
    with zipfile.ZipFile(path, 'w') as z:
        for name, data in (('manifest.json', (json.dumps(man, indent=2) + '\n').encode()), ('DoomTubed.dll', dll),
                           ('LICENSE.txt', text('LICENSE')), ('NOTICE.txt', text('NOTICE.txt')),
                           ('INSTALL.txt', INSTALL.replace('\n', '\r\n').encode())):
            i = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
            i.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(i, data)
    print(path)
    if not a.repo:
        return
    data = open(path, 'rb').read()
    home = 'https://github.com/' + a.repo
    entry = {'id': GUID, 'kind': 'bepinex', 'name': NAME, 'author': AUTHOR, 'description': description, 'home': home,
             'license': a.license, 'tags': ['levels', 'gameplay'],
             'versions': [{'version': version, 'url': f'{home}/releases/download/{version}/{file}', 'file': file,
                           'size': len(data), 'sha256': hashlib.sha256(data).hexdigest(), 'game_builds': BUILDS,
                           'retubed_min': RETUBED, 'dependencies': [{'id': 'retubed.tubekit', 'min_version': TUBEKIT}]}]}
    out = os.path.join(a.out, GUID + '.json')
    with open(out, 'w', encoding='utf-8', newline='\n') as f:
        f.write(json.dumps(entry, indent=2) + '\n')
    print(out)
    v = entry['versions'][0]
    form = [('Mod ID', GUID), ('Kind', 'BepInEx plugin (.dll or .zip)'), ('Name', NAME), ('Author', AUTHOR),
            ('Description', description), ('Home page', home), ('License', a.license), ('Version', version),
            ('Download', v['url']), ('SHA-256', v['sha256']), ('Game builds tested', ', '.join(BUILDS)),
            ('Lowest RETUBED version', RETUBED), ('Dependencies', 'retubed.tubekit ' + TUBEKIT),
            ('Tags', ', '.join(entry['tags']))]
    out = os.path.join(a.out, 'SUBMIT.txt')
    with open(out, 'w', encoding='utf-8', newline='\r\n') as f:
        f.write('\n\n'.join(k + ':\n' + x for k, x in form) + '\n')
    print(out)


main()
