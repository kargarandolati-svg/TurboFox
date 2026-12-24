# Releasing TurboFox

## 1. Get a signing identity (once)
- Organisation in the EU, UK, US or Canada, or individual in the US or Canada: Azure Artifact Signing (paid).
- Individual elsewhere: an OV code signing certificate on a token or cloud key.
- Open source project: the SignPath Foundation programme (it signs through its own service, not tools\Sign.ps1).

Check the providers' current terms. A new certificate can still trigger a SmartScreen warning until it has a reputation.

## 2. Build a signed release on your PC
Needs the .NET 10 SDK, Inno Setup and the Windows SDK.

```powershell
$env:CTF_REPO = 'owner/repository'          # a public repository, or updates cannot be downloaded
$env:CTF_CERT_THUMBPRINT = '…'              # or CTF_SIGN_DLIB and CTF_SIGN_METADATA
.\build-installer.ps1 -RequireSignature
```

## 3. Test on Windows 10 and Windows 11
On a clean PC or VM of each, run as administrator:

```powershell
.\tools\Test-Release.ps1 -Setup dist\caffero-TurboFox-Setup-1.0.0.exe -RequireSignature
```

Then work through TESTING.md by hand. Also test once on a PC without the WebView2 Runtime.
Windows 10 is past its normal end of support (October 2025); say which Windows 10 editions you support.

## 4. Publish
Create a GitHub release tagged `v1.0.0` and upload the signed setup file and `dist\latest.json` together.
If CI already made a draft for the tag, replace BOTH of its files with your signed ones (the hash must match), then publish.

## 5. Check updating before you rely on it
Install 1.0.0, publish a signed 1.0.1 as a test, and use View > Check for updates. Do this before sharing 1.0.0 widely.
