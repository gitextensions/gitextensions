"""Build one deterministic Git Extensions repository fixture in a new directory."""

import argparse
import json
import os
from pathlib import Path
import subprocess


class Repository:
    def __init__(self, path):
        self.path = path
        self.sequence = 0
        self.git('init', '--quiet', '--initial-branch=main', '--object-format=sha1', '--template=')
        self.git('config', 'user.name', 'Parity Committer')
        self.git('config', 'user.email', 'committer@example.invalid')
        self.git('config', 'core.autocrlf', 'false')
        self.git('config', 'core.filemode', 'false')
        self.git('config', 'core.quotePath', 'false')

    def git(self, *arguments, payload=None):
        # Fixture history is independent of personal Git configuration, templates and time.
        environment = {key: value for key, value in os.environ.items() if not key.startswith('GIT_')}
        author = ('Parity Author', 'Ada Example', 'Mika Example', 'Núria Example')[self.sequence % 4]
        timestamp = f'{1577836800 + 2371 * self.sequence} +0000'
        environment.update(GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM='1',
                           GIT_AUTHOR_NAME=author, GIT_AUTHOR_EMAIL=f'author-{self.sequence % 4}@example.invalid',
                           GIT_COMMITTER_NAME='Parity Committer', GIT_COMMITTER_EMAIL='committer@example.invalid',
                           GIT_AUTHOR_DATE=timestamp, GIT_COMMITTER_DATE=timestamp)
        result = subprocess.run(['git', '-C', self.path, *arguments], input=payload, env=environment,
                                stdout=subprocess.PIPE, check=True)
        return result.stdout.decode('utf-8').strip()

    def write(self, path, contents):
        destination = self.path / path
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_bytes(contents.encode('utf-8') if isinstance(contents, str) else contents)

    def blob(self, contents):
        return self.git('hash-object', '-w', '--stdin',
                        payload=contents.encode('utf-8') if isinstance(contents, str) else contents)

    def commit(self, tree, subject, *parents):
        self.sequence += 1
        arguments = ['commit-tree', tree]
        for parent in parents:
            arguments.extend(('-p', parent))
        return self.git(*arguments, payload=(subject + '\n').encode('utf-8'))

    def ref(self, name, target):
        self.git('update-ref', name, target)


def build(root, variant):
    root.mkdir()
    for folder in ('repository', 'component'):
        (root / folder).mkdir()
    component = Repository(root / 'component')
    component.write('component.txt', 'Shared submodule revision\n')
    component.git('add', 'component.txt')
    component_head = component.commit(component.git('write-tree'), 'Submodule fixture')
    component.ref('refs/heads/main', component_head)
    component.git('reset', '--hard', '--quiet', component_head)

    repo = Repository(root / 'repository')
    seed = {
        '.gitattributes': '*.bin binary\n*.txt text eol=lf\n',
        '.gitmodules': '[submodule "clean"]\n\tpath = modules/clean\n\turl = ../component\n'
                       '[submodule "dirty"]\n\tpath = modules/dirty\n\turl = ../component\n',
        'README.md': '# Representative repository\n\nHistory, refs, and working tree fixtures.\n',
        'portal.txt': 'Repository picker fixture\n',
        'conflict.txt': 'Common ancestor\n',
        'staged.txt': 'Original staged file\n',
        'unstaged.txt': 'Original unstaged file\n',
        'rename-me.txt': 'A tracked name to rename\n',
        'delete-me.txt': 'A tracked file to delete\n',
        'mode-change.sh': '#!/bin/sh\nexit 0\n',
        'binary.bin': bytes(range(256)),
    }
    for name, contents in seed.items():
        repo.write(name, contents)
    repo.git('add', '--all')
    for module in ('clean', 'dirty'):
        repo.git('update-index', '--add', '--cacheinfo', f'160000,{component_head},modules/{module}')
    tree = repo.git('write-tree')
    initial = repo.commit(tree, 'Prepare working tree and submodules')

    history = [initial]
    for number in range(1, 129):
        # Change real blobs on the main line so older selections have useful diffs.
        repo.write('portal.txt', f'Repository picker fixture\nMain revision {number:03}\n')
        repo.git('add', 'portal.txt')
        tree = repo.git('write-tree')
        subject = {
            11: '',
            32: 'A deliberately long subject ' + 'that continues beyond the visible revision column ' * 5,
            55: 'First subject line\nsecond subject line\n\nA separate commit body.',
            71: 'تجربة تاريخ المستودع – שינוי בקובץ',
            128: 'Prepare release notes for the next update',
        }.get(number, f'Main revision {number:03}')
        history.append(repo.commit(tree, subject, history[-1]))

        if number == 28:
            documentation = repo.commit(tree, 'Update the command examples', history[22])
            packaging = repo.commit(tree, 'Keep packaging notes with the release', history[23])
            history[-1] = repo.commit(tree, 'Merge documentation and packaging', history[-1], documentation, packaging)
        elif number == 51:
            unrelated = repo.commit(tree, 'Independent root from the imported history')
            history[-1] = repo.commit(tree, 'Join the imported history', history[-1], unrelated)
        elif number == 80:
            left = repo.commit(tree, 'Review command options', history[69])
            right = repo.commit(tree, 'Review configuration defaults', history[72])
            left_merge = repo.commit(tree, 'Merge defaults into the command review', left, right)
            right_merge = repo.commit(tree, 'Merge commands into the configuration review', right, left)
            nested = repo.commit(tree, 'Integrate the two reviews', left_merge, right_merge)
            history[-1] = repo.commit(tree, 'Merge the reviewed changes', history[-1], nested)
        elif number == 114:
            maintenance = repo.commit(tree, 'Update maintenance instructions', history[99])
            history[-1] = repo.commit(tree, 'Merge maintenance instructions', history[-1], maintenance)

    tip = history[-1]
    if variant == 'wide-graph':
        heads = []
        for number in range(1, 37):
            head = repo.commit(tree, f'Parallel graph lane {number:02}', history[82 + number])
            repo.ref(f'refs/heads/parallel/lane-{number:02}', head)
            heads.append(head)
        tip = repo.commit(tree, 'Merge thirty-six parallel lines of work', tip, *heads)

    repo.ref('refs/heads/main', tip)
    repo.ref('refs/heads/long-lived/left', left_merge)
    repo.ref('refs/heads/long-lived/right', right_merge)
    repo.ref('refs/heads/history/imported', unrelated)
    repo.ref('refs/heads/review/release', tip)
    repo.ref('refs/heads/topics/日本語/مرحبا', history[71])
    repo.ref('refs/heads/topics/' + 'long-reference-name-' * 4 + 'end', history[96])
    repo.ref('refs/heads/tracking/ahead-behind', left)
    repo.ref('refs/heads/tracking/gone-upstream', history[97])
    repo.ref('refs/remotes/origin/main', history[122])
    repo.ref('refs/remotes/origin/tracking/ahead-behind', right)
    repo.ref('refs/remotes/origin/display/release', tip)
    repo.git('remote', 'add', 'origin', '../origin.git')
    repo.git('branch', '--set-upstream-to=origin/main', 'main')
    repo.git('branch', '--set-upstream-to=origin/tracking/ahead-behind', 'tracking/ahead-behind')
    repo.git('config', 'branch.tracking/gone-upstream.remote', 'origin')
    repo.git('config', 'branch.tracking/gone-upstream.merge', 'refs/heads/tracking/gone-upstream')
    repo.git('tag', 'v1.0', history[47])
    repo.git('tag', '-a', 'v1.1', '-m', 'Representative release', tip)
    repo.git('notes', 'add', '-m', 'This note ships with the fixture.', history[71])

    stash_index = repo.commit(tree, 'Index on main: fixture', tip)
    for message in ('First parked change', 'Second parked change'):
        repo.write('unstaged.txt', message + '\n')
        repo.git('add', 'unstaged.txt')
        stash = repo.commit(repo.git('write-tree'), f'On main: {message}', tip, stash_index)
        repo.git('update-ref', '--create-reflog', '-m', f'On main: {message}', 'refs/stash', stash)

    if variant == 'image-preview':
        # The Browse tree reads the selected commit, never a staged or untracked picture.
        # Keep main identical to the other variants and select this additional revision.
        repo.git('read-tree', tip)
        icon = Path(__file__).resolve().parents[2] / 'src/app/GitUI/Resources/Icons/DashboardFolderGit.png'
        preview = repo.blob(icon.read_bytes())
        repo.git('update-index', '--add', '--cacheinfo', f'100644,{preview},preview.png')
        repo.ref('refs/heads/image-preview', repo.commit(repo.git('write-tree'), 'Preview a repository icon', tip))

    repo.git('reset', '--hard', '--quiet', tip)
    for module in ('clean', 'dirty'):
        repo.git('-c', 'protocol.file.allow=always', 'clone', '--quiet', '--no-hardlinks',
                 str(component.path), f'modules/{module}')
    repo.git('submodule', 'absorbgitdirs')
    repo.git('worktree', 'add', '--quiet', '-b', 'linked-checkout', str(root / 'linked-checkout'), history[109])
    repo.git('clone', '--bare', '--quiet', '--no-hardlinks', '.', str(root / 'origin.git'))

    if variant == 'mixed':
        repo.write('staged.txt', 'Staged replacement\n')
        repo.write('unstaged.txt', 'Unstaged replacement\n')
        repo.write('untracked.txt', 'Untracked file\n')
        repo.write('binary.bin', b'\x00\x01\x02\xff' * 24)
        repo.write('modules/dirty/component.txt', 'Dirty submodule worktree\n')
        (repo.path / 'delete-me.txt').unlink()
        repo.git('add', 'staged.txt')
        repo.git('mv', 'rename-me.txt', 'renamed.txt')
        repo.git('update-index', '--chmod=+x', 'mode-change.sh')
    elif variant == 'conflicted':
        conflict = [repo.blob(text) for text in ('Common ancestor\n', 'Our change\n', 'Their change\n')]
        records = ['0 ' + '0' * 40 + '\tconflict.txt']
        records.extend(f'100644 {oid} {stage}\tconflict.txt' for stage, oid in enumerate(conflict, 1))
        repo.git('update-index', '--index-info', payload=('\n'.join(records) + '\n').encode('utf-8'))
        repo.write('conflict.txt', '<<<<<<< HEAD\nOur change\n=======\nTheir change\n>>>>>>> long-lived/right\n')
        repo.write('.git/MERGE_HEAD', right_merge + '\n')
        repo.write('.git/MERGE_MSG', 'Merge long-lived/right\n')
    elif variant == 'detached':
        repo.git('switch', '--quiet', '--detach', history[71])

    return {
        'variant': variant,
        'head': repo.git('rev-parse', 'HEAD'),
        'refs': repo.git('show-ref').splitlines(),
        'index': repo.git('ls-files', '--stage').splitlines(),
        'status': repo.git('status', '--porcelain=v1', '--untracked-files=all').splitlines(),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path, help='New directory for the fixture and its local companion repositories')
    parser.add_argument('--variant', choices=('mixed', 'clean', 'conflicted', 'detached', 'wide-graph', 'image-preview'), default='mixed')
    args = parser.parse_args()
    print(json.dumps(build(args.directory.resolve(), args.variant), ensure_ascii=True, indent=2))


if __name__ == '__main__':
    main()
