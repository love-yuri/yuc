"""构建 Windows x64 Native AOT，推送当前分支和版本标签，发布 GitHub Latest Release。"""

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
FILES = ("yuc.exe", "LICENSE")


def git(*args: str) -> str:
    return subprocess.check_output(["git", *args], cwd=ROOT, encoding="utf-8").strip()


def workspace(*, preview: bool = False) -> tuple[str, str, str]:
    if not preview and git("status", "--porcelain", "--untracked-files=normal"):
        raise RuntimeError("请先提交本次改动，或用 --local-only 仅在本地构建。")
    branch = git("branch", "--show-current")
    if not preview and not branch:
        raise RuntimeError("请先切换到要发布的分支。")
    return git("rev-parse", "HEAD"), branch, git("remote", "get-url", "--push", "--all", "origin")


def repository(remote: str) -> str:
    match = re.fullmatch(r"(?:https://|ssh://git@|git@)github\.com[:/]([\w.-]+/[\w.-]+?)(?:\.git)?/?", remote)
    if not match:
        raise RuntimeError("origin 必须只有一个指向 github.com 仓库的推送地址。")
    return match[1]


def version_for(remote: str, head: str) -> tuple[str, bool, str | None]:
    """返回本次版本、是否已打标签、上一版提交。续传时仍按原来的提交区间生成说明。"""
    refs = {}
    for line in git("ls-remote", "--tags", remote).splitlines():
        sha, ref = line.split()
        refs[ref.removeprefix("refs/tags/")] = sha
    versions = [tag for tag in refs if re.fullmatch(r"[1-9][0-9]*\.[0-9]", tag)]
    if not versions:
        return "1.0", False, None
    versions.sort(key=lambda tag: tuple(map(int, tag.split("."))))
    latest = versions[-1]
    commit = refs.get(latest + "^{}", refs[latest])
    if commit == head:
        previous = versions[-2] if len(versions) > 1 else None
        return latest, True, refs.get(previous + "^{}", refs[previous]) if previous else None
    if subprocess.run(["git", "merge-base", "--is-ancestor", commit, head], cwd=ROOT).returncode:
        raise RuntimeError(f"当前分支未包含远端最新版 {latest}，请先同步代码。")
    major, minor = map(int, latest.split("."))
    version = f"{major + 1}.0" if minor == 9 else f"{major}.{minor + 1}"
    return version, False, commit


def release_notes(repo: str, version: str, head: str, previous: str | None) -> str:
    base = f"https://github.com/{repo}"
    notes = (f"[下载 yuc.exe]({base}/releases/download/{version}/yuc.exe) · Windows x64 Native AOT\n\n"
             f"[源码 {head[:12]}]({base}/commit/{head}) · [许可证]({base}/blob/{head}/LICENSE)\n")
    if previous:
        log = git("log", "--no-merges", "--format=%s", f"{previous}..{head}")
        changes = re.findall(r"^(?:feat|fix|perf)(?:\([^)\n]+\))?!?: (.+)$", log, re.M)
        if changes:
            notes += "\n## 本版更新\n\n" + "".join(f"- {change}\n" for change in changes)
        notes += f"\n[全部变更]({base}/compare/{previous}...{head})\n"
    return notes


def build(version: str | None = None) -> dict[str, bytes]:
    # MSBuild 从环境读取 Version，仅正式发布时设置 Windows 文件版本。
    env = dict(os.environ, Version=f"{version}.0") if version else None
    subprocess.run(["cmd", "/d", "/c", "publish-aot.bat"], cwd=ROOT, env=env, check=True)
    output = ROOT / "publish"
    subprocess.run([output / "yuc.exe", "--help"], cwd=ROOT, check=True, stdout=subprocess.DEVNULL)
    files = {name: (output / name).read_bytes() for name in FILES}
    if files["LICENSE"] != (ROOT / "LICENSE").read_bytes():
        raise RuntimeError("publish/LICENSE 与源码许可证不一致。")
    for name, data in files.items():
        if not data:
            raise RuntimeError(f"构建产物为空：{name}")
        print(f"[OK] {output / name}  {len(data):,} bytes  SHA256 {hashlib.sha256(data).hexdigest()}")
    return files


def matches_asset(asset: dict, name: str, data: bytes) -> bool:
    return (asset["name"] == name and asset["state"] == "uploaded" and asset["size"] == len(data)
            and asset.get("digest") == "sha256:" + hashlib.sha256(data).hexdigest())


def github_token() -> str:
    token = os.getenv("GH_TOKEN") or os.getenv("GITHUB_TOKEN")
    if not token and shutil.which("gh"):
        auth = subprocess.run(["gh", "auth", "token", "--hostname", "github.com"],
                              capture_output=True, text=True)
        if auth.returncode == 0:
            token = auth.stdout.strip()
    if not token:
        raise RuntimeError("请先运行 gh auth login，或设置有仓库 Contents 写权限的 GH_TOKEN / GITHUB_TOKEN。")
    return token


class GitHub:
    def __init__(self, repo: str):
        self.repo = repo
        self.token = github_token()

    def request(self, path: str, method: str = "GET", *, data: bytes | None = None, **fields):
        host = "uploads.github.com" if data is not None else "api.github.com"
        headers = {"Authorization": f"Bearer {self.token}", "Accept": "application/vnd.github+json",
                   "Content-Type": "application/octet-stream" if data is not None else "application/json"}
        url = f"https://{host}/repos/{self.repo}/releases{path}"
        request = urllib.request.Request(url, json.dumps(fields).encode() if fields else data, headers, method=method)
        try:
            with urllib.request.urlopen(request, timeout=120) as response:
                return None if response.status == 204 else json.load(response)
        except urllib.error.HTTPError as error:
            raise RuntimeError(f"GitHub {method} {path} 失败，HTTP {error.code} {error.reason}") from error

    def find(self, version: str, head: str) -> dict | None:
        # 按标签查询单个 Release 看不到尚未发布的草稿。
        page = 1
        while True:
            releases = self.request(f"?per_page=100&page={page}")
            matches = [release for release in releases if release["tag_name"] == version]
            if len(matches) > 1:
                raise RuntimeError(f"存在多个 {version} Release，请先检查草稿。")
            if matches:
                release = matches[0]
                if release["draft"]:
                    if f"<!-- yuc-release:{head} -->" not in (release["body"] or ""):
                        raise RuntimeError(f"已有其他来源的 {version} 草稿，未覆盖。")
                    if any(asset["name"] not in FILES for asset in release["assets"]):
                        raise RuntimeError("草稿中存在额外附件，请先检查草稿。")
                return release
            if len(releases) < 100:
                return None
            page += 1

    def publish(self, version: str, head: str, notes: str, files: dict[str, bytes]) -> str:
        marker = f"<!-- yuc-release:{head} -->"
        draft = self.find(version, head)
        if not draft:
            draft = self.request("", "POST", tag_name=version, target_commitish=head,
                                 name=f"yuc {version}", body=notes + marker, draft=True)
        if not draft["draft"]:
            raise RuntimeError(f"Release {version} 已存在，未覆盖。")
        existing = {asset["name"]: asset for asset in draft["assets"]}
        path = f"/{draft['id']}"
        for name, data in files.items():
            asset = existing.get(name)
            if asset and matches_asset(asset, name, data):
                print(f"[OK] 复用已校验的 {name}")
                continue
            if asset:
                self.request(f"/assets/{asset['id']}", "DELETE")
            print(f"[UPLOAD] {name}")
            uploaded = self.request(f"{path}/assets?name={name}", "POST", data=data)
            if not matches_asset(uploaded, name, data):
                raise RuntimeError(f"{name} 上传校验失败，已保留草稿，可重新运行。")
        result = self.request(path, "PATCH", body=notes, draft=False, make_latest="true")
        if result["draft"] or result["tag_name"] != version:
            raise RuntimeError("GitHub 未确认发布成功。")
        return result["html_url"]


def main() -> None:
    parser = argparse.ArgumentParser(prog="release.bat", description=__doc__, allow_abbrev=False)
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--preview", action="store_true", help="读取远端标签，预览当前提交的版本和说明，不构建、不推送")
    modes.add_argument("--local-only", action="store_true", help="只构建并校验 publish/yuc.exe 和 LICENSE，不发布")
    args = parser.parse_args()
    if args.local_only:
        build()
        return

    head, branch, remote = workspace(preview=args.preview)
    repo = repository(remote)
    version, tagged, previous = version_for(remote, head)
    notes = release_notes(repo, version, head, previous)
    print(f"[RELEASE] {repo}  {version}  {head[:12]}" + ("  已有标签" if tagged else ""))
    if args.preview:
        print(notes)
        return

    github = GitHub(repo)
    existing = github.find(version, head)
    if existing and not existing["draft"]:
        if tagged and any(a["name"] == "yuc.exe" and a["state"] == "uploaded" for a in existing["assets"]):
            print(f"[OK] 该提交已发布：{existing['html_url']}")
            return
        raise RuntimeError(f"Release {version} 已存在，未覆盖。")

    files = build(version)
    if workspace() != (head, branch, remote):
        raise RuntimeError("构建期间提交、分支或发布仓库发生变化，已停止发布。")
    if version_for(remote, head) != (version, tagged, previous):
        raise RuntimeError("构建期间远端版本发生变化，请重新预览后发布。")
    # 续传时保留已有的附注标签，不能用提交 SHA 替换标签对象。
    refs = [f"{head}:refs/heads/{branch}"]
    if not tagged:
        refs.append(f"{head}:refs/tags/{version}")
    git("push", "--atomic", "--no-follow-tags", "origin", *refs)
    print(f"[OK] 已推送 {branch} 和标签 {version}")
    print(f"[OK] 已发布 {github.publish(version, head, notes, files)}")


if __name__ == "__main__":
    try:
        main()
    except (OSError, RuntimeError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"[ERROR] {error}")
