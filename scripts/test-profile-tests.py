#!/usr/bin/env python3
import collections
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest import mock
import xml.etree.ElementTree as ET

spec = importlib.util.spec_from_file_location('test_profile', Path(__file__).with_name('test-profile.py'))
profile = importlib.util.module_from_spec(spec)
spec.loader.exec_module(profile)
PREFIX = 'DavidHome.Lensarr.Tests.'


class TestProfiles(unittest.TestCase):
    def test_exact_filters_cannot_select_prefix_collisions(self):
        selected = [PREFIX + 'Rules.Read', PREFIX + 'RulesExtra.ReadLong']
        self.assertEqual(profile.exact_filter(selected), 'FullyQualifiedName=' + selected[0] + '|FullyQualifiedName=' + selected[1])
        self.assertNotIn('~', profile.exact_filter(selected))
        with self.assertRaises(ValueError):
            profile.exact_filter([])

    def test_manifest_rejects_duplicate_missing_profiles_and_filter_injection(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'profiles.json'
            data = {p: [PREFIX + p + '.Case'] for p in profile.PROFILES}
            path.write_text(json.dumps(data))
            profile.load_profiles(path)
            data['integration'].append(data['unit'][0])
            path.write_text(json.dumps(data))
            with self.assertRaisesRegex(ValueError, 'Duplicate classification'):
                profile.load_profiles(path)
            data['integration'].pop()
            data['unit'] = [PREFIX + 'Rules.Case|FullyQualifiedName~Browser']
            path.write_text(json.dumps(data))
            with self.assertRaisesRegex(ValueError, 'Invalid fully qualified'):
                profile.load_profiles(path)
            path.write_text('{"unit": [], "unit": []}')
            with self.assertRaisesRegex(ValueError, 'Duplicate manifest key'):
                profile.load_profiles(path)

    def test_new_and_retired_methods_fail_closed(self):
        methods = {'unit': [PREFIX + 'Rules.Case']}
        with self.assertRaisesRegex(ValueError, 'unclassified'):
            profile.validate_methods(methods, {PREFIX + 'Rules.Case', PREFIX + 'Rules.NewCase'})
        with self.assertRaisesRegex(ValueError, 'stale'):
            profile.validate_methods(methods, set())

    def test_multiline_values_do_not_become_additional_tests(self):
        output = 'VSTest\nThe following Tests are available:\n    First ("line\r\n    Second (fake)\nend")\n    Second (True)\n'
        counter = profile.display_counter(output, {PREFIX + 'Rules.First', PREFIX + 'Rules.Second'})
        self.assertEqual(counter.total(), 2)
        self.assertEqual(counter['First ("line\\r\\n    Second (fake)\\nend")'], 1)
        self.assertEqual(counter['Second (True)'], 1)
        self.assertEqual(sum(profile.case_hashes(counter).values()), 2)
        self.assertNotIn('fake', json.dumps(profile.case_hashes(counter)))

    def test_default_settings_disable_opt_ins_and_use_exact_positive_filter(self):
        methods = [PREFIX + 'Rules.Case']
        root = ET.fromstring(profile.settings(methods, True))
        self.assertEqual(root.findtext('RunConfiguration/TestCaseFilter'), 'FullyQualifiedName=' + methods[0])
        self.assertEqual([p.attrib['value'] for p in root.findall('TestRunParameters/Parameter')], ['false', 'false'])
        self.assertIn('value="true"', profile.settings(methods))

    def test_project_default_applies_only_without_an_explicit_filter(self):
        expected = str(profile.UNIT_SETTINGS).encode()
        with mock.patch.object(profile.subprocess, 'check_output', side_effect=[expected, b'']):
            profile.validate_project_defaults(PREFIX + 'Optional.Case')
        with mock.patch.object(profile.subprocess, 'check_output', side_effect=[expected, expected]):
            with self.assertRaisesRegex(ValueError, 'must not intersect'):
                profile.validate_project_defaults(PREFIX + 'Optional.Case')
        with mock.patch.object(profile.subprocess, 'check_output', return_value=b'/tmp/wrong-default.runsettings'):
            with self.assertRaisesRegex(ValueError, 'must default'):
                profile.validate_project_defaults(PREFIX + 'Optional.Case')

    def test_required_unit_profile_cannot_be_partially_selected(self):
        data = {p: [PREFIX + p + '.Case'] for p in profile.PROFILES}
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'unit.runsettings'
            path.write_text(profile.settings(data['unit'], True))
            with mock.patch.object(profile, 'load_profiles', return_value=data), mock.patch.object(profile, 'UNIT_SETTINGS', path), mock.patch.object(profile, 'inventory', side_effect=AssertionError('must reject before discovery')):
                with self.assertRaisesRegex(ValueError, 'only within an optional profile'):
                    profile.main(['unit', '--method', data['unit'][0]])
                with self.assertRaisesRegex(ValueError, 'only within an optional profile'):
                    profile.main(['integration', '--method', PREFIX + 'Other.NotClassified'])

    def test_actual_trx_requires_all_cases_methods_and_success_without_skips(self):
        ns = 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / 'results.trx'
            for outcome in ['Passed', 'NotExecuted', 'Failed']:
                path.write_text(f'<TestRun xmlns="{ns}"><TestDefinitions><UnitTest id="id"><TestMethod className="{PREFIX}Rules" name="Case"/></UnitTest></TestDefinitions><Results><UnitTestResult testId="id" testName="Case (True)" outcome="{outcome}"/></Results></TestRun>')
                expected = collections.Counter({'Case (True)': 1})
                if outcome == 'Passed':
                    self.assertTrue(profile.audit_trx(path, expected, [PREFIX + 'Rules.Case'], True)['complete'])
                    with self.assertRaises(ValueError):
                        profile.audit_trx(path, collections.Counter({'Case (True)': 2}), [PREFIX + 'Rules.Case'], True)
                    with self.assertRaises(ValueError):
                        profile.audit_trx(path, expected, [PREFIX + 'Other.Case'], True)
                else:
                    with self.assertRaises(ValueError):
                        profile.audit_trx(path, expected, [PREFIX + 'Rules.Case'], True)


if __name__ == '__main__':
    unittest.main()
