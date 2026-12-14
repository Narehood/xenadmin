# Windows startup and signing

These checks apply to the shell `XcpNgCenter.Shell.exe`. For an installed
copy, use [installer repair](desktop-installers.md) to restore owned files.
The classic
WinForms client has separate logs and requires the .NET Desktop Runtime.

## Try a single safe launch

From the extracted directory, run `.\XcpNgCenter.Shell.exe --safe-mode`.
This launch uses software rendering and skips automatic password prompts,
server connections and background update checks. It retains your profile,
certificate checks and password protection. Manually connecting is still
possible. Launch normally to restore normal behavior.

Open **Settings → Diagnostics** for runtime versions, recent launches and
a report you can save locally. **Compare with ZIP** reads a trusted Windows
archive of the same version. It counts missing or changed root binaries and
runtime metadata using SHA-256. It does not establish a publisher identity,
check extra files or repair files. Review the report before sharing it.

## When the window does not open

1. Record the time, installed version, exact message and affected file. A
   screenshot of a Windows prompt helps distinguish a reputation warning,
   a policy block and a missing dependency. Review Windows Security →
   Protection history and Event Viewer → Windows Logs → Application. For
   managed machines, also check Microsoft → Windows → CodeIntegrity →
   Operational with your administrator. Leave protection settings enabled.
2. Open `%LOCALAPPDATA%\XCP-ng\XCP-ng Center Shell`. Match the UTC time,
   process ID and build in `startup-trace.log` to the failed launch. The
   in-process trace begins with `process-start` and reaches
   `post-window-startup` after the main window appears. The previous segment
   is kept as `startup-trace.log.previous` when the log exceeds 128 KiB.
3. A managed startup exception writes `startup-crash.log` with the last
   stage, exception types, error codes and stack frames. A previous crash
   file can outlive successful launches. Review logs before sharing them.
   Never send profile files, server lists, device keys or passwords.
4. If there is no new trace, check the extraction, Windows events and access
   to the log directory. The executable, Windows loader or .NET host can
   fail before managed logging starts. Missing logs alone cannot establish
   a Windows block.

Keep the old folder intact. Extract the **whole trusted release** into a
fresh, user-writable directory and run the executable there. User settings
live outside the application folder. If the shell reports unreadable
certificate pins or saved credentials, restore access to the profile or
recover the affected file from a trusted backup before restarting.

## Compare an installation with its release

Use Windows PowerShell in a source checkout and a trusted ZIP of the same
version. Adjust the two paths to your installation.

```powershell
./scripts/Test-WindowsInstall.ps1 -InstallDirectory "$HOME\Apps\XCP-ng Center Shell" -ArchivePath "$HOME\Downloads\shell.zip"
```

The checker reports missing or changed root executables, DLLs and runtime
metadata by comparing SHA-256 hashes without running the app. It also reports
the executable's Authenticode status. It ignores extra files and subfolders.
Verify the ZIP's origin independently.

## Release signing

The manual release workflow supports [Microsoft Artifact Signing](https://github.com/Azure/artifact-signing-action)
with [Azure login through OpenID Connect](https://github.com/Azure/login).
Ordinary builds and PRs do not sign. The release default is unsigned.

1. Set up a public-trust signing profile for the verified publisher.
   Grant the release identity the signing role on that profile. Restrict
   federated credentials to the intended repository and protected release
   refs, including `beta` only if beta releases should be signed.
2. Set repository variables `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`,
   `AZURE_SUBSCRIPTION_ID`, `WINDOWS_SIGNING_ENDPOINT`,
   `WINDOWS_SIGNING_ACCOUNT` and `WINDOWS_SIGNING_PROFILE`. The endpoint must
   match the signing account's region. No private key is stored in the repo.
3. Set `WINDOWS_SIGNING_ENABLED` to `true` once the identity is ready. An
   empty setting or `false` leaves signing off. Enabled runs stop on an
   authentication, signing or verification failure.

The workflow signs the apphost and six first-party DLLs with SHA-256 and
an RFC 3161 timestamp. It checks Windows trust, timestamps and matching
publisher subjects before creating and testing the ZIP. Third-party binaries
retain their original signatures. Native installers use that same signed
payload. The MSI is signed before embedding it in the EXE, which is then
signed separately. Both installers must pass publisher and timestamp checks
and native installation acceptance before release. Verify a signed download on a
clean Windows device under the deployment policy in use.

[SmartScreen](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
can still warn about a new signed build. [Smart App Control](https://learn.microsoft.com/en-us/windows/apps/develop/smart-app-control/overview)
can also evaluate individual binaries. A self-signed certificate does not
establish public publisher trust.
