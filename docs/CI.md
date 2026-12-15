# Build agents and CI

vMac-M as a build runner: each job in a VM of its own that goes when the job is done, runners for GitHub Actions and GitLab, signing certificates for one build, templates made from a description file, an HTTP API for other programs, test reports while the tests run, and single Mac apps on the Windows desktop when you need one. [README.md](../README.md) has the overview, [CLI.md](CLI.md) every command and option, and [GUIDE.md](GUIDE.md) the rest of vMac-M. The PowerShell module has a cmdlet for each command here, such as `Invoke-VMacJob`, `New-VMacTemplate`, `Add-VMacRunner` and `Invoke-VMacApi` ([CLI.md](CLI.md#powershell-module)).

- [Jobs in one-time VMs](#jobs-in-one-time-vms)
- [Signing certificates for one build](#signing-certificates-for-one-build)
- [Templates from a vmacfile](#templates-from-a-vmacfile)
- [Simulators that are ready](#simulators-that-are-ready)
- [Runners for GitHub Actions](#runners-for-github-actions)
- [GitLab Runner](#gitlab-runner)
- [The control plane](#the-control-plane)
- [Test reports while the tests run](#test-reports-while-the-tests-run)
- [One Mac app on the desktop](#one-mac-app-on-the-desktop)
- [When something doesn't work](#when-something-doesnt-work)

## Jobs in one-time VMs

```powershell
vmacmctl run-job xcode-27 --script build.sh --copy . --artifact "build/*.ipa" --out artifacts
```

`run-job` makes a linked clone of a template, starts it with no window, runs the script in macOS, brings the artifacts to Windows, and deletes the clone. The clone takes under a second to make and holds only what the job writes. Nothing a job does reaches the template or another job, so jobs of one template run side by side, as many as the PC's processors and memory carry.

What the script prints shows in the terminal while it runs. The exit code is the script's: 124 where it ran out of time, 130 after Ctrl+C. The clone goes in every case, also after a failure or Ctrl+C.

| The job | |
|---|---|
| Runs | `--script FILE`, a script file of Windows (its line ends are made macOS's), or a command after the options: `vmacmctl run-job xcode-27 xcodebuild -version` |
| As | the user macOS signs in by itself, so that the Simulator and the keychain work as at the Mac; `--user NAME` names another, and a template that signs no one in runs the job as root |
| In | its own folder `~/vmac-job`, or `--cd FOLDER` |
| Starts with | `--copy PATH`: a file or folder of Windows in the job's folder; `--copy PATH=MACPATH` puts it elsewhere |
| Knows | `--env NAME=VALUE`, and `--pass-env NAME` for a variable of the build agent such as a secret. They reach the script in a file only its user reads, never on a command line. `CI=true`, `VMACM_JOB` and `VMACM_JOB_DIR` are set. |
| Leaves | `--artifact MACPATH`, with `*` and `?` where wanted, into `--out FOLDER` |
| Writes live | `--results FOLDER`: a folder of Windows the job writes while it runs. macOS has it at `$VMACM_RESULTS`; a log or a report written there is on Windows at once. |
| Is stopped after | `--timeout SECONDS` (3600) |
| Runs on | `--cpus N` and `--memsize MB`, where the template's are too many for several jobs at once |

`--keep failed` leaves the clone, shut down, where the job failed: `vmacmctl start job-1a2b3c --view window` shows what went wrong, and `vmacmctl delete job-1a2b3c --yes` deletes it. `-j` prints the result as JSON on the last lines: the exit code, the seconds each step took, and the artifacts.

A template for jobs has vMac-M's tools in it and, for most builds, an account that macOS signs in by itself. [Templates from a vmacfile](#templates-from-a-vmacfile) builds one; any VM becomes one with `vmacmctl clone VM --name xcode-27 --linked --template` while it is shut down.

On a PC that does nothing else, macOS answers about half a minute after a clone starts, and its user is signed in half a minute after that: a job that printed macOS's version ended 97 seconds after its command. While other VMs work, a start took two to five minutes on the test PC: an emulated processor shares the PC's with them. A job that must begin at once takes a VM that [stands by](#simulators-that-are-ready).

QEMU keeps the code it translates for macOS's programs, so that a program's first run takes less time. The clones of a template share one file of it (`data\bases\code`): each job starts with what the jobs before it translated, and the first job after a new template translates everything itself. `vmacmctl set TEMPLATE --keep-code off` leaves it out for a template's jobs; [GUIDE.md](GUIDE.md#translated-code) has the details.

A job whose program is cut off, by a restart of Windows or a build agent that kills it, leaves its clone behind. The next `run-job` deletes such clones, and so do vMac-M's service at its start and `vmacmsrvctl cleanup`.

## Signing certificates for one build

```powershell
$env:BUILD_CERTIFICATE = '<the .p12 file in Base64>'
$env:BUILD_CERTIFICATE_PASSWORD = '<its password>'
vmacmctl xcode-archive App.xcodeproj --scheme App --destination generic:iOS --method app-store-connect `
    --keychain-cert BUILD_CERTIFICATE --provisioning-profile BUILD_PROFILE
```

`--keychain-cert` gives one run its signing certificate. vMac-M makes a keychain in macOS for that run, unlocked, puts the certificate and its private key in, and puts the keychain first in the user's list, so `codesign` and `xcodebuild` find the identity and ask nothing. Provisioning profiles go where Xcode looks for them. When the command has ended, the keychain is deleted, the list of keychains is as before, and the profiles this put there are gone, also after a failure. The keychain's own password is made in macOS and never leaves it.

| Option | |
|---|---|
| `--keychain-cert FILE` | a `.p12` file of Windows, as Keychain Access exports a certificate with its private key |
| `--keychain-cert NAME` | the name of an environment variable that holds the `.p12` file in Base64, as CI systems keep secrets (`base64 -i cert.p12`) |
| `--keychain-cert auto` | reads `VMACM_CERTIFICATE`, `VMACM_CERTIFICATE_PASSWORD` and `VMACM_PROVISIONING_PROFILE`; further ones end in `_2`, `_3` and so on |
| `--keychain-cert-password NAME` | the variable with the certificate's password. Without it: `NAME_PASSWORD` after the certificate's variable, else `P12_PASSWORD`. |
| `--provisioning-profile FILE` or `NAME` | a `.mobileprovision` or `.provisionprofile` file, or a variable with it in Base64 |

`--keychain-cert` and `--provisioning-profile` repeat. `exec`, `run-job`, `xcode-build`, `xcode-test` and `xcode-archive` take them. The certificate, its password and the profiles travel through macOS's guest agent into files only the job's user reads; none of them stands on a command line or in a log. A script finds the keychain's path in `$VMACM_KEYCHAIN` (with `run-job` and `exec --live`).

The certificate is the one you sign with at your desk. `macos\signing.sh` gets a development certificate and a profile from Apple's developer website into your login keychain ([README.md](../README.md#xcode-and-your-iphone)); Keychain Access exports it with its private key (**My Certificates**, right-click, **Export**) as the `.p12` file, and `[Convert]::ToBase64String([IO.File]::ReadAllBytes('cert.p12'))` in PowerShell turns that into the text a CI system keeps as a secret.

## Templates from a vmacfile

```powershell
vmacmctl build -f vmacfile.yaml
```

A vmacfile describes a template. `build` makes it: macOS from Apple's installer, or a clone of another template; an account; settings; Xcode; simulator runtimes; Homebrew packages; a CI runner; files; and scripts of your own. The result is a template, ready for `run-job`, the runners and `vmacmctl clone`.

```yaml
name: xcode-27
from: ipsw                    # macOS from Apple's installer; or the name of a template to clone
cpus: 8
memory: 16G
disk: 256G

user:
  name: ci
  password: env:CI_PASSWORD   # the text itself, or env:NAME for a variable of Windows
  # admin: true, auto-login: true

settings:
  timezone: UTC
  computer-name: ci-mac
  remote-login: true
  screen-lock: false
  sudo-without-password: true
  spotlight: false

xcode:
  xip: C:\Downloads\Xcode_27.2.xip
  simulators: [iOS]

homebrew:
  packages: [xcbeautify, swiftlint, fastlane]

runner:
  github: latest

copy:
  - from: scripts
    to: ~/scripts

run:
  - name: Ruby gems
    run: |
      set -e
      gem install --user-install cocoapods
  - as: root
    run: softwareupdate --schedule off

warm:
  simulators: [iPhone 17]
```

**No Setup Assistant.** macOS's own guest agent runs as root from the first start, before any account exists. Through it `build` makes the account, marks macOS's setup as done and turns automatic login on. A new account's first sign-in still brings macOS's first-run assistant with its page for an Apple Account; `build` reads the pages from the screen with Windows' text recognition and clicks the choice that sets nothing up on each (**Other Sign-In Options > Sign in Later in Settings**, **Skip**, **Not Now**, **Continue**), until the assistant has ended and the desktop shows. Where a page shows that it does not know, it stops, keeps a picture of the screen in the VM's folder and says how to go on.

**A build that stopped goes on.** The VM in the making keeps a record of the steps that are done. After a failed step, or Ctrl+C, the same command goes on from that step; a step whose text changed runs again. `--fresh` discards the unfinished VM and starts over. `--check` reads the file and lists the steps, and builds nothing. `--replace` puts the new template in the place of one of the same name once it is built.

| Setting | |
|---|---|
| `name` | the template's name: up to 26 letters, digits and hyphens |
| `display-name`, `description` | what the Control Center shows |
| `from` | `ipsw` (the default), or a template or shut-down VM to start as a clone of; `linked: false` makes that clone a full copy |
| `ipsw` | an IPSW file, or `latest`; without it, the macOS vMac-M was tested with, which it downloads (23.8 GB) |
| `cpus`, `memory`, `disk`, `resolution` | as for `vmacmctl create`: `memory: 16G`, `disk: 256G`, `resolution: 1920x1080` |
| `template` | `false` leaves a VM in place of a template |
| `user` | `name`, `password`, and where wanted `full-name`, `admin: false`, `auto-login: false`. Needed with `from: ipsw`; with a clone, the account is added, or its steps run as the one the clone signs in. |
| `settings` | `timezone`, `computer-name`, `remote-login`, `screen-lock`, `sudo-without-password`, `spotlight` |
| `env` | variables for every step; a value `env:NAME` takes a variable of Windows |
| `xcode` | `xip`: Apple's Xcode archive, a file of Windows, which macOS unpacks into `/Applications` and checks; `app`: the Xcode to select where none is unpacked; `simulators`: platforms whose runtime Xcode downloads (`iOS`, `tvOS`, `watchOS`, `visionOS`); `simulator-runtimes`: runtime images (`.dmg`) of Windows to add. The license is accepted and the first launch done, unless `accept-license: false` or `first-launch: false`. |
| `homebrew` | `packages`, `casks`, `taps`; `homebrew: true` installs Homebrew alone. Xcode stays the selected developer folder where Homebrew installs Apple's Command Line Tools. |
| `runner` | `github: latest` or a version puts GitHub's runner into `~/actions-runner`; `gitlab: latest` or a version puts GitLab Runner into `/usr/local/bin`. macOS downloads each from its maker and checks it against the maker's SHA-256 sum. |
| `copy` | a list of `from` (a file or folder of Windows, from the vmacfile's folder where it is no whole path) and `to` (its path in macOS, with `~/` for the account's home; with a `/` at the end, the folder it goes into under its own name); `owner` names another account than the vmacfile's for it, such as `root` |
| `run` | a list of steps: `run` or `script` with the commands, or `script-file` with a file of Windows; `name`; `as: root`; `timeout` in seconds (3600); `env`. A step that fails stops the build. |
| `warm` | `simulators`: devices to start once, so that clones start them quickly |
| `clean` | `false` keeps Homebrew's downloads and build data in the template |

Files of Windows that the vmacfile names (`xip`, `simulator-runtimes`, `copy`) reach macOS through a read-only shared folder; nothing is copied on Windows first. Secrets belong in variables: `password: env:CI_PASSWORD` in the file, and `--pass-env NAME` on the command line for the steps.

Apple gives Xcode's archive only to a signed-in developer account: download `Xcode_27.2.xip` from developer.apple.com yourself and name the file. Unpacking and checking it is long work for macOS on an emulated processor; it happens once for each template.

## Simulators that are ready

A simulated device's first start prepares its data for several minutes. Two things keep that out of a job.

```powershell
vmacmctl simulator-warm xcode-27 --device "iPhone 17" --standby 1
```

`simulator-warm` starts the device once inside the template itself, waits until macOS has finished the work of that first start, and shuts the device down again. Every clone made from then on starts the device in a fraction of that time. The vmacfile's `warm` does the same while a template is built. On an emulated processor the first start's work takes far longer than the minutes it takes a Mac: `simulator-warm` gives it up to 45 minutes and says whether macOS had settled by then.

`--standby 1`, and `vmacmctl standby xcode-27 --simulator "iPhone 17"`, go further: a clone is started ahead, its user signed in, the device running, and then paused. A paused VM keeps its memory on Windows and uses no processor time. `vmacmctl run-job xcode-27 --standby ...` takes it: the job's script runs within a few seconds, with the device up. On the test PC a simulated iPhone 17 started in 88 seconds in a clone of a template that `simulator-warm` had prepared; a job that took a standby VM had its script running six seconds after the command, and the device answered four seconds later.

```powershell
vmacmctl standby-list
vmacmctl run-job xcode-27 --standby --script ui-tests.sh --results reports
vmacmctl standby xcode-27 --simulator "iPhone 17"      # the next one
```

A standby VM serves one job and goes with it; the runners prepare the next by themselves (`--standby N`). Its shared folders were set when it started, so a job's `--results` folder reaches it through the VM's transfer folder: what the job writes is on Windows within two seconds. Standby VMs last until a job takes them, `vmacmctl standby-remove` removes them, or Windows restarts. Each holds its memory while it waits: 8 GB for a VM of 8 GB.

vMac-M keeps a ready VM in memory and does not write its state to a file. The graphics card of a VM keeps its state in the PC's graphics adapter, where no file reaches it, so QEMU cannot save and load such a VM.

## Runners for GitHub Actions

```powershell
$env:GH_TOKEN = '<a token>'
vmacmsrvctl runner add ios --repo my-org/my-app --template xcode-27 --max 2 --token-env GH_TOKEN
```

A runner watches a repository's queue. For each job that waits for its labels it makes a clone of the template, registers GitHub's runner in it for that one job, and lets it run; the clone goes with the job. Up to `--max` jobs run at once.

```yaml
# .github/workflows/build.yml
jobs:
  build:
    runs-on: [self-hosted, macOS, ARM64, vmac-m]
    steps:
      - uses: actions/checkout@v4
      - run: xcodebuild -scheme App -destination 'platform=iOS Simulator,name=iPhone 17' test
```

| | |
|---|---|
| The template | has GitHub's runner in `~/actions-runner` of the account macOS signs in: `runner: github` in a vmacfile, or `vmacmctl runner-install VM github` in a running VM before it becomes a template. `--runner-folder` names another folder in the user's home. |
| The token | a fine-grained token with **Administration: read and write** and **Actions: read** on the repository, or a classic token with `repo` ticked; for `--org NAME`, with `admin:org`. It comes from a variable (`--token-env NAME`) or the input (`--token-stdin`), never on the command line, and is kept encrypted by Windows for this PC. |
| The labels | `self-hosted,macOS,ARM64,vmac-m`, or `--labels`. A job is the runner's when all labels of its `runs-on` are among them. |
| Several repositories | `--org NAME --repo NAME/app --repo NAME/lib`: the runners register with the organization, in its default runner group or the one `--runner-group ID` names |
| Ready VMs | `--standby 1` keeps a VM that stands by; a job then begins within seconds |
| GitHub Enterprise Server | `--api-url https://HOST/api/v3` |

The runners work inside vMac-M's Windows service (`vmacmsrvctl service install`), which starts with Windows, or in a terminal with `vmacmsrvctl runner run`. A change by `runner add`, `set` or `remove` takes effect within seconds. `vmacmsrvctl runner status` shows each runner, the jobs that wait and the VMs at work; `vmacmsrvctl runner check NAME` asks GitHub once and says what it answers.

A runner looks at the queue every 20 seconds (`--poll`). A clone whose runner gets no job within 5 minutes goes, with its registration (`--idle-seconds`). After a clone that could not run its job, for a template without the runner in it for one, the next clone waits: half a minute, then twice as long after each failure in a row, up to ten minutes. `vmacmsrvctl runner status` says why.

A change to a runner while its jobs run waits for them: the runner takes no further job, and works with the new settings once they are done.

**One VM that rests between jobs.** `vmacmsrvctl runner add mac --repo my-org/my-app --vm buildmac --token-env GH_TOKEN` watches the queue for a VM in which you registered GitHub's runner yourself (`./config.sh`, and `./svc.sh install` so that it starts with macOS). While jobs wait, vMac-M starts the VM, or lets a paused one run on; once no job is left for `--idle-seconds`, it pauses the VM (`--idle pause`) or shuts it down (`--idle stop`). A job that still runs keeps the VM on: vMac-M looks for the runner's worker in macOS before it lets the VM rest. What a job leaves in the VM stays for the next.

## GitLab Runner

GitLab Runner starts the VMs itself, through its custom executor. Install GitLab Runner for Windows on this PC and register it (`gitlab-runner register`, with the executor `custom`). Then:

```powershell
vmacmsrvctl runner gitlab-config --template xcode-27
```

prints the lines for the `[[runners]]` section of GitLab Runner's `config.toml`. From then on GitLab Runner calls `vmacmctl gitlab-executor` for each job: a clone of the template for the job, each of the job's scripts in macOS, and the clone's end. `concurrent` in `config.toml` says how many jobs run at once.

The template needs GitLab Runner in macOS too, which the job's scripts call for caches and artifacts (`runner: gitlab` in a vmacfile, or `vmacmctl runner-install VM gitlab`), and `git`, which Xcode brings. A job chooses another template with the variable `VMACM_TEMPLATE` in `.gitlab-ci.yml`. `--standby` in the printed lines takes a VM that stands by. A job's VM whose job GitLab Runner never finished, because the PC restarted for one, goes with the next job or `vmacmsrvctl cleanup`.

## The control plane

```powershell
vmacmsrvctl api enable
vmacmsrvctl api status
```

The control plane is an HTTP API for programs that make VMs, run jobs and read logs: build farms, the plugins of CI servers, scripts. vMac-M's service hosts it, or `vmacmsrvctl api run` in a terminal.

| | |
|---|---|
| The pipe | `\\.\pipe\vMac-M.api`: Windows lets administrators and the account that turned the control plane on open it. No token. |
| The port | `http://127.0.0.1:7310`: every request brings `Authorization: Bearer TOKEN`. `vmacmsrvctl api token` prints the token, `--new` makes another. `--port 0` turns the port off. |
| Another address | `vmacmsrvctl api enable --address 0.0.0.0` lets other computers reach the port. It carries plain HTTP: keep it to a network you trust, or put a TLS proxy before it. |

```powershell
$token = vmacmsrvctl api token
$head = @{ Authorization = "Bearer $token" }
$job = Invoke-RestMethod http://127.0.0.1:7310/v1/jobs -Method Post -Headers $head -ContentType application/json -Body (@{
    template = 'xcode-27'; script = "xcodebuild -version`nsw_vers"; artifacts = @('build/*.log'); out = 'C:\ci\out'
} | ConvertTo-Json)
curl.exe -s -H "Authorization: Bearer $token" "http://127.0.0.1:7310/v1/jobs/$($job.id)/log?follow=1"
Invoke-RestMethod "http://127.0.0.1:7310/v1/jobs/$($job.id)" -Headers $head
```

`vmacmsrvctl api request GET /v1/vms` sends a request through the pipe from a terminal.

| Request | |
|---|---|
| `GET /v1/info` | vMac-M's version, the PC's processors and memory, free space, how many VMs, job VMs and standby VMs |
| `GET /v1/vms`, `GET /v1/templates` | the VMs (with `?jobs=1` those of jobs too) and the templates |
| `POST /v1/vms` | a new VM: `{"from": "TEMPLATE", "name": "NEW"}`, with `"linked": false` for a full copy, `"cpus"`, `"memoryMB"`, `"template": true` |
| `GET /v1/vms/NAME`, `DELETE /v1/vms/NAME` | one VM; `?force=1` deletes one that runs |
| `POST /v1/vms/NAME/start`, `stop`, `restart`, `pause`, `resume` | `start` takes `{"wait": true}` to answer once macOS has started; `stop` takes `{"kill": true}` |
| `POST /v1/vms/NAME/exec` | `{"command": ["xcodebuild", "-version"]}` or `{"script": "..."}`, with `"user"`, `"env"`, `"cwd"`, `"timeout"`. The answer is a line of JSON for each piece the command prints (`{"stdout": "..."}`, `{"stderr": "..."}`), and `{"exitCode": 0}` at its end. |
| `GET /v1/vms/NAME/log` | QEMU's log of the VM; `?of=serial` its serial console |
| `POST /v1/jobs` | a job as `run-job` runs it: `"template"`, `"script"` (its text) or `"command"` (a list of words), `"user"`, `"env"`, `"cwd"`, `"copy"` (a list of `{"from": "C:\\src", "to": "src"}`), `"artifacts"`, `"out"`, `"results"`, `"timeout"`, `"cpus"`, `"memoryMB"`, `"keep"`, `"standby"`, `"label"`, `"signing"`. The answer names the job's `id`; the job runs in its turn (`--max-jobs`, 2 at once). |
| `GET /v1/jobs`, `GET /v1/jobs/ID` | the jobs, and one: `queued`, `running`, `succeeded`, `failed` or `cancelled`, with its result once it ended |
| `GET /v1/jobs/ID/log` | what the job printed; vMac-M's own lines about its steps begin with `#` |
| `GET /v1/jobs/ID/artifacts`, `GET /v1/jobs/ID/artifacts/PATH` | the list of the job's artifacts, and one file's bytes: a program on another computer takes them this way |
| `GET /v1/jobs/ID/results`, `GET /v1/jobs/ID/results/PATH` | the same for what the job writes into `$VMACM_RESULTS` while it runs, with `"results": true` in the job |
| `DELETE /v1/jobs/ID` | stops a job; its VM is deleted |
| `POST /v1/builds`, `GET /v1/builds/ID`, `GET /v1/builds/ID/log` | a template from a vmacfile, as `vmacmctl build`: `{"file": "C:\\ci\\vmacfile.yaml"}` or the file's text as `"vmacfile"`, with `"fresh"`, `"replace"`, `"env"` |
| `GET /v1/runners` | the runners and their VMs |
| `GET /v1/log` | vMac-M's log |

Every log takes `?lines=N` for its last lines (200; 0 for all) and `?follow=1` to stay open and send what comes, until the job has ended or the client leaves. Answers are JSON; an error is `{"error": "..."}` with a status of 400 and above.

A job's files: `"out"` and `"results"` name folders of this PC by their whole paths, as `"from"` in `"copy"` does. Without `"out"`, the artifacts go to `jobs\ID\artifacts` in the data folder; `"results": true` gives the job a results folder beside it. A job's `"signing"` holds `"certificates"`, a list of `{"p12": "BASE64", "password": "..."}`, and `"profiles"`, a list of Base64 texts.

A change by `vmacmsrvctl api enable` or `api token --new` takes effect within seconds, and the jobs that run go on. `vmacmsrvctl api disable` stops them. The list of jobs is the running control plane's: it begins empty when the service starts, and the logs of earlier jobs stay in `logs\jobs` in the data folder.

## Test reports while the tests run

```powershell
vmacmctl xcode-test App.xcodeproj --destination simulator:"iPhone 17" --junit reports\junit.xml --result-bundle reports
```

`--junit FILE` writes a JUnit XML report, the form CI servers read. vMac-M writes it anew after each test that ends, so a build's page shows results during the run; at the end it holds what Xcode's result bundle says, with each failure's message. `--results FILE` does the same as JSON.

`--result-bundle FOLDER` brings Xcode's result bundle (`.xcresult`) to Windows while the tests run. Xcode writes the bundle into a folder that macOS shares with Windows, and vMac-M carries what is new into FOLDER every two seconds and takes out what Xcode deletes, so FOLDER holds the bundle as the Mac has it; no `vmacmctl copy` at the end is needed. A Swift package tested on the Mac itself runs through `swift test`, which writes no result bundle; `--junit` and `--results` give its reports the same way.

After a test that failed on a simulated or real device, Xcode collects that device's diagnostics, which took ten minutes on the test PC's emulated processor. vMac-M turns that off; `--test-diagnostics` turns it on for a run whose failure needs them.

Inside a job, `run-job --results FOLDER` gives the script a folder of Windows at `$VMACM_RESULTS` for anything it writes: `xcodebuild test -resultBundlePath "$VMACM_RESULTS/App.xcresult"`.

## One Mac app on the desktop

```powershell
vmacmctl launch-app macos Xcode
```

`launch-app` opens one Mac app on the Windows desktop, and nothing else of the VM: the app's windows, each on its own, as in Coherence. Windows that other apps had open in macOS before stay there; a window that opens afterwards shows, whichever app it belongs to, so the Simulator that Xcode starts shows beside Xcode.

- A VM that is off starts with its window off the screen. Its apps' windows are all that shows; the Control Center shows the VM in its window, or in Coherence as a whole, when you want it.
- A VM that runs with no window shows the app's windows through a viewer inside the vMac-M app, which reads the VM's screen from QEMU. That holds for the VMs vMac-M's service started, too: the service lets go of the VM for as long as the app shows, and takes it again afterwards.
- A few seconds after the last window is closed, nothing of the VM shows any more. A VM with no window runs on as before, and its display rests.

The viewer gives the VM's display the size and the scale of the PC's screen: on a screen that Windows scales by 150 % or more, macOS draws two pixels a point, so its text is as sharp as Windows' and its apps are as large as Windows' own. The picture comes through QEMU's display server, up to 30 times a second (measured at 5120 by 2784 pixels), and reading it there costs the PC some processor time while the picture moves. A VM that started with its own window draws straight from the PC's graphics adapter, and is the better choice for long work in an app.

**Start menu.** A Mac app added to Windows' **Open with** (`vmacmctl open-with VM --add Xcode`, or **Settings > Coherence**) gets a shortcut in the Start menu, in the folder **vMac-M**: **Xcode (macOS)**. Windows' search finds it by the app's name, and it opens the app as `launch-app` does. `--no-shortcut` adds an app without one.

macOS must have a user signed in for an app to open: turn on automatic login in macOS (**System Settings > Users & Groups**), or build the VM's template with a vmacfile.

**A display that rests.** While nobody looks at a VM's screen, its display runs at one refresh a second: the VM has no window and no viewer, or Coherence shows none of macOS's windows. macOS draws a picture for each refresh of its display, so it then draws next to nothing. With an animation that never ends on macOS's screen, the PC's graphics adapter worked 0.4 % for the VM in place of 15 %, and macOS's compositor took 2 % of a processor in place of 58 %. The display runs at its own rate again within moments of a window that shows or a viewer that reads the screen; a single `vmacmctl screenshot` leaves it at rest. macOS runs a display of so low a rate at two pixels a point, so a resting display without a window has twice its pixels each way for that time: everything on it keeps its size and place, and a picture of it is twice as large each way. A VM with a window of its own rests where Windows scales its screen by 150 % or more, where macOS has two pixels a point at any rate. Tests that drive a Mac app by its windows draw at one picture a second too in a VM with no window; `vmacmctl set VM --display-rest off`, or **Settings > Hardware > Display at rest**, keeps the display at its rate. The simulated devices of Xcode keep their own pace: an app in a simulated iPhone got 59 refreshes a second in a VM whose display rested.

## When something doesn't work

| What you see | What to do |
|---|---|
| `run-job`: "runs. Jobs start from a template, or from a VM that is shut down" | Shut the VM down, or make a template of it: `vmacmctl clone VM --name NAME --linked --template`. |
| A job runs as root, and the Simulator does not start | The template signs no one in. Turn on automatic login in macOS, or build the template with a vmacfile's `user`. |
| "macOS does not show the transfer folder" | The template has no tools of vMac-M, or old ones: start it as a VM (`vmacmctl set NAME --template off`), run `vmacmctl installtools NAME`, shut it down, and make it a template again. |
| "The signing keychain could not be made ... The password may be wrong" | Name the variable with the `.p12` file's password: `--keychain-cert-password NAME`. A `.p12` made by OpenSSL 3 needs `-legacy` to be read by macOS. |
| `build` stops at the first-run assistant | Windows has no text recognition for the account's languages (**Settings > Time & language**), or the page is new. Go through the assistant once in the VM's window, shut the VM down, and run `build` again. |
| `build`: "The simulated device ... did not start" | The name is no device of this Xcode: `xcrun simctl list devicetypes` in macOS lists them. |
| A runner's status shows "GitHub answered ... with 403" or 404 | The token lacks a right: see [the token](#runners-for-github-actions). `vmacmsrvctl runner set NAME --token-env NAME` saves a new one. |
| A runner's VM "got no job" and goes | Another runner took the job, or the job's `runs-on` names a label the runner does not have. `vmacmsrvctl runner check NAME` counts the jobs that wait for its labels. |
| `runner set`: "is a word too many" | PowerShell splits a list with commas into words: put it in quotes, `--labels "self-hosted,macOS"`. |
| "There is no GitHub runner in ~/actions-runner" | Put it into the template: `runner: github` in the vmacfile, or `vmacmctl runner-install`. |
| The control plane answers 401 | Send `Authorization: Bearer TOKEN` with the token of `vmacmsrvctl api token`. |
| `launch-app`: "runs with no window and shows none from the start it had" | The VM started with a vMac-M before this one. Shut it down and start it again. |
| VMs of jobs stay in the Control Center's group **Jobs** | A job was cut off. `vmacmsrvctl cleanup` deletes them. |
