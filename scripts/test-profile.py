#!/usr/bin/env python3
"""Exact, exhaustively classified test profiles; optional suites are never the default."""
import argparse
import collections
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

PROFILES = ('unit', 'integration', 'browser', 'performance', 'tooling')
ROOT = Path(__file__).resolve().parent.parent
ASSEMBLY = ROOT / 'tests/DavidHome.Lensarr.Tests/bin/Release/net10.0/DavidHome.Lensarr.Tests.dll'
MANIFEST = ROOT / 'tests/test-profiles.json'
UNIT_SETTINGS = ROOT / 'tests/unit.runsettings'
NAMESPACE = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError('Duplicate manifest key: ' + key)
        result[key] = value
    return result


def load_profiles(path=MANIFEST):
    profiles = json.loads(Path(path).read_text(), object_pairs_hook=unique_object)
    if set(profiles) != set(PROFILES):
        raise ValueError('The manifest must contain exactly: ' + ', '.join(PROFILES))
    owners = {}
    for profile, methods in profiles.items():
        if not isinstance(methods, list) or not methods:
            raise ValueError('Each profile must contain explicit methods: ' + profile)
        for method in methods:
            if not isinstance(method, str) or not re.fullmatch(r'DavidHome\.Lensarr\.Tests\.[A-Za-z0-9_]+\.[A-Za-z0-9_]+', method):
                raise ValueError('Invalid fully qualified method in ' + profile)
            if method in owners:
                raise ValueError('Duplicate classification: ' + method)
            owners[method] = profile
    return profiles


def exact_filter(methods):
    if not methods:
        raise ValueError('Refusing an empty test selection')
    return '|'.join('FullyQualifiedName=' + method for method in sorted(methods))


def settings(methods, unit=False):
    root = ET.Element('RunSettings')
    config = ET.SubElement(root, 'RunConfiguration')
    ET.SubElement(config, 'TestCaseFilter').text = exact_filter(methods)
    parameters = ET.SubElement(root, 'TestRunParameters')
    for name in ('BrowserTests', 'VersionTests'):
        ET.SubElement(parameters, 'Parameter', name=name, value='false' if unit else 'true')
    ET.indent(root)
    return '<?xml version="1.0" encoding="utf-8"?>\n' + ET.tostring(root, encoding='unicode') + '\n'


def validate_methods(profiles, actual):
    classified = {method for methods in profiles.values() for method in methods}
    missing = actual - classified
    stale = classified - actual
    if missing or stale:
        raise ValueError('Classification differs from discovery; unclassified=' + repr(sorted(missing)) + '; stale=' + repr(sorted(stale)))


def normalize_display(value):
    return value.replace('\r', r'\r').replace('\n', r'\n')


def display_counter(output, methods):
    """VSTest displays multiline DataRows literally; only split outside quoted values."""
    names = {method.rsplit('.', 1)[1] for method in methods}
    boundary = re.compile(r'^    (?:' + '|'.join(re.escape(name) for name in sorted(names, key=len, reverse=True)) + r')(?: \(|[\r\n]*$)')
    entries = []
    current = []
    quoted = False
    escaped = False
    for line in output.splitlines(keepends=True):
        if not quoted and boundary.match(line):
            if current:
                entries.append(normalize_display(''.join(current).rstrip('\r\n')))
            current = [line[4:]]
        elif current:
            current.append(line)
        if current:
            for character in line:
                if escaped:
                    escaped = False
                elif character == '\\' and quoted:
                    escaped = True
                elif character == '"':
                    quoted = not quoted
    if current:
        entries.append(normalize_display(''.join(current).rstrip('\r\n')))
    if not entries or quoted:
        raise ValueError('Could not read a complete nonempty discovery inventory')
    return collections.Counter(entries)


def case_hashes(counter):
    # Do not duplicate raw DataRow sample payloads/credentials in inventory metadata.
    return {hashlib.sha256(name.encode()).hexdigest(): count for name, count in sorted(counter.items())}


def discover(settings_path, directory, label):
    target = directory / (label + '-methods.txt')
    environment = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en-US')
    base = ['dotnet', 'vstest', str(ASSEMBLY), '--Settings:' + str(settings_path)]
    subprocess.run(base + ['/ListFullyQualifiedTests', '/ListTestsTargetPath:' + str(target)], check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=environment)
    methods = set(target.read_text().splitlines())
    result = subprocess.run(base + ['--ListTests'], check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=environment)
    return methods, display_counter(result.stdout.decode(), methods)


def validate_project_defaults(optional_method):
    project = ROOT / 'tests/DavidHome.Lensarr.Tests/DavidHome.Lensarr.Tests.csproj'
    command = ['dotnet', 'msbuild', str(project), '-nologo', '-getProperty:RunSettingsFilePath']
    default = subprocess.check_output(command, stderr=subprocess.PIPE).decode().strip()
    if not default or Path(default).resolve() != UNIT_SETTINGS.resolve():
        raise ValueError('Plain dotnet test must default to the checked-in unit settings')
    explicit = subprocess.check_output(command + ['-p:VSTestTestCaseFilter=FullyQualifiedName=' + optional_method], stderr=subprocess.PIPE).decode().strip()
    if explicit:
        raise ValueError('Explicit on-demand filters must not intersect the default unit filter')


def inventory(profiles, destination):
    validate_project_defaults(profiles['tooling'][0])
    expected = {method for methods in profiles.values() for method in methods}
    with tempfile.TemporaryDirectory(prefix='lensarr-test-discovery-') as temporary:
        directory = Path(temporary)
        actual, all_cases = discover(ROOT / 'tests/ci.runsettings', directory, 'all')
        validate_methods(profiles, actual)
        combined = collections.Counter()
        records = {}
        counters = {}
        for profile, methods in profiles.items():
            path = directory / (profile + '.runsettings')
            path.write_text(settings(methods, profile == 'unit'))
            selected, cases = discover(path, directory, profile)
            if selected != set(methods):
                raise ValueError('Exact filter selected unexpected methods: ' + profile)
            combined.update(cases)
            counters[profile] = cases
            records[profile] = {'methods': sorted(selected), 'methodCount': len(selected), 'caseCount': cases.total(), 'expectedCaseCounterSha256': case_hashes(cases)}
        if combined != all_cases:
            raise ValueError('Profile DataRows do not partition full discovery')
    destination.mkdir(parents=True, exist_ok=True)
    report = {'methodCount': len(expected), 'caseCount': all_cases.total(), 'methodSetsDisjoint': True, 'caseCounterUnionMatches': True, 'plainUnitDefaultVerified': True, 'explicitFilterOverrideVerified': True, 'profiles': records}
    (destination / 'inventory.json').write_text(json.dumps(report, indent=2) + '\n')
    print('Discovery: ' + ', '.join(profile + '=' + str(records[profile]['caseCount']) + ' cases/' + str(records[profile]['methodCount']) + ' methods' for profile in PROFILES))
    return counters


def audit_trx(path, expected_cases, expected_methods, require_pass):
    root = ET.parse(path).getroot()
    definitions = {}
    for test in root.findall('t:TestDefinitions/t:UnitTest', NAMESPACE):
        method = test.find('t:TestMethod', NAMESPACE).attrib
        definitions[test.attrib['id']] = method['className'].split(',')[0] + '.' + method['name']
    results = root.findall('t:Results/t:UnitTestResult', NAMESPACE)
    actual_cases = collections.Counter(normalize_display(result.attrib['testName']) for result in results)
    actual_methods = {definitions[result.attrib['testId']] for result in results}
    outcomes = collections.Counter(result.attrib['outcome'] for result in results)
    complete = actual_cases == expected_cases and actual_methods == set(expected_methods)
    report = {'expectedCases': expected_cases.total(), 'actualCases': actual_cases.total(), 'expectedMethods': len(expected_methods), 'actualMethods': len(actual_methods), 'complete': complete, 'outcomes': dict(outcomes), 'missingCaseCounterSha256': case_hashes(expected_cases - actual_cases), 'extraCaseCounterSha256': case_hashes(actual_cases - expected_cases)}
    path.with_suffix('.inventory.json').write_text(json.dumps(report, indent=2) + '\n')
    if not complete or (require_pass and outcomes != {'Passed': expected_cases.total()}):
        raise ValueError('TRX did not execute the complete selected profile successfully; see inventory artifact')
    return report


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('profile', choices=PROFILES, default='unit', nargs='?')
    parser.add_argument('--inventory-only', action='store_true')
    parser.add_argument('--write-unit-settings', action='store_true')
    parser.add_argument('--method', help='One exact method for an explicitly requested optional suite')
    args = parser.parse_args(argv)
    profiles = load_profiles()
    canonical = settings(profiles['unit'], True)
    if args.write_unit_settings:
        UNIT_SETTINGS.write_text(canonical)
        return 0
    if UNIT_SETTINGS.read_text() != canonical:
        raise ValueError('unit.runsettings is stale; run --write-unit-settings and review the diff')
    if args.method and (args.profile == 'unit' or args.method not in profiles[args.profile]):
        raise ValueError('Exact method selection is allowed only within an optional profile')
    destination = ROOT / 'artifacts/tests' / args.profile
    counters = inventory(profiles, destination)
    if args.inventory_only:
        return 0
    methods = [args.method] if args.method else profiles[args.profile]
    run_settings = destination / 'selected.runsettings'
    run_settings.write_text(settings(methods, args.profile == 'unit'))
    expected_cases = counters[args.profile]
    if args.method:
        with tempfile.TemporaryDirectory(prefix='lensarr-selected-discovery-') as temporary:
            _, expected_cases = discover(run_settings, Path(temporary), 'selected')
    # Downloaded build artifacts retain producer-machine paths; rebind only existing checkout assets.
    runtime_manifest = ASSEMBLY.parent / 'DavidHome.Lensarr.staticwebassets.runtime.json'
    data = json.loads(runtime_manifest.read_text())
    for index, content_root in enumerate(data['ContentRoots']):
        _, separator, suffix = content_root.partition('/src/DavidHome.Lensarr/')
        restored = ROOT / 'src/DavidHome.Lensarr' / suffix
        if not separator or not restored.is_dir():
            raise ValueError('Unexpected or missing restored static asset directory')
        data['ContentRoots'][index] = str(restored) + '/'
    runtime_manifest.write_text(json.dumps(data))
    trx = destination / ('results-' + args.profile + '.trx')
    trx.unlink(missing_ok=True)
    trx.with_suffix('.inventory.json').unlink(missing_ok=True)
    result = subprocess.run(['dotnet', 'vstest', str(ASSEMBLY), '--Settings:' + str(run_settings), '--Logger:console;verbosity=minimal', '--Logger:trx;LogFileName=' + trx.name, '--ResultsDirectory:' + str(destination)])
    if trx.exists():
        audit_trx(trx, expected_cases, methods, True)
    elif result.returncode == 0:
        raise ValueError('Test runner produced no actual TRX')
    return result.returncode


if __name__ == '__main__':
    try:
        sys.exit(main())
    except (ValueError, OSError, ET.ParseError, subprocess.CalledProcessError) as error:
        print('Test profile verification failed: ' + str(error), file=sys.stderr)
        sys.exit(1)
