# Automatic updates

The unconfigured 2.1.0 installer works offline. The owner needs to supply two trust anchors at build time. Put the RSA public key in v2/update-public.pem and the SHA-256 fingerprint of the code-signing certificate in v2/publisher.sha256. The public key signs the release manifest through its offline private counterpart. Use a trusted code-signing certificate for both the application and installer. Verify the certificate fingerprint with PowerShell.

~~~powershell
$cert = (Get-AuthenticodeSignature .\dist\SmartPomodoro-2.1.0-Setup.exe).SignerCertificate
$cert.GetCertHashString('SHA256')
~~~

For local signing set SMARTPOMODORO_SIGNTOOL to the Windows SDK SignTool path and SMARTPOMODORO_CERT to the installed certificate thumbprint. Run Build.ps1, then SignUpdate.ps1 on the final installer. Verify the signature with OpenSSL using the same public key distributed in the app. Retain the exact bytes of update.json and update.sig.

For GitHub Actions use the protected release environment. Set UPDATE_PUBLIC_KEY and PUBLISHER_SHA256 as variables. If signing in CI, use the secrets SIGNING_PFX_BASE64, SIGNING_PASSWORD and UPDATE_PRIVATE_KEY. CALENDAR_PUBLIC_JSON is optional. Only use CI for exportable keys authorized for that purpose. Otherwise sign locally. The manual workflow produces artifacts and requires a separate publishing decision. [GitHub secrets](https://docs.github.com/en/actions/concepts/security/secrets)

The app checks GitHub Releases over HTTPS on startup and periodically. Notify waits for the user. Download is the default and requires confirmation for installation. On exit installs silently only after a genuine exit and state save. Windows verifies the publisher and the app rechecks the signed size and SHA-256 before launching. Tray hiding never launches an installer. Incomplete downloads are removed. A failed installation requires manual recovery. See [owner guide](../OWNER_SETUP_GUIDE.md).
