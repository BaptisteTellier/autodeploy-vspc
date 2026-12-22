# Creates a self-signed code-signing certificate for LAB use: sign.p12, protected by a random
# password written to sign.p12.password (both ignored by git). build.bat / build.sh use them.
# For production, sign with a real code-signing certificate: put it in sign.p12 and set
# SIGN_CERT_PASSWORD.
$ErrorActionPreference = 'Stop'

$cert = New-SelfSignedCertificate -Subject "CN=Autodeploy for VSPC (lab), OU=Use for testing purposes ONLY" `
                                  -FriendlyName "AutodeployVspcLabSigning" `
                                  -Type CodeSigning `
                                  -KeyUsage DigitalSignature `
                                  -KeyLength 3072 `
                                  -KeyAlgorithm RSA `
                                  -HashAlgorithm SHA256 `
                                  -Provider "Microsoft Enhanced RSA and AES Cryptographic Provider" `
                                  -CertStoreLocation "Cert:\CurrentUser\My"

# Random password: 32 bytes, Base64 (44 characters).
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
$plain = [Convert]::ToBase64String($bytes)
$password = ConvertTo-SecureString -String $plain -Force -AsPlainText

Export-PfxCertificate -Cert $cert -FilePath ".\sign.p12" -Password $password | Out-Null
Set-Content -Path ".\sign.p12.password" -Value $plain -NoNewline -Encoding ascii
# Public part only, to trust the lab certificate on the VSPC server if it asks for it.
Export-Certificate -Cert $cert -FilePath ".\sign.cer" | Out-Null

# The private key stays only in sign.p12.
$store = New-Object System.Security.Cryptography.X509Certificates.X509Store("My", "CurrentUser")
$store.Open("ReadWrite")
$store.Remove($cert)
$store.Close()

Write-Host "Lab certificate created: sign.p12 (password in sign.p12.password). Thumbprint: $($cert.Thumbprint)"
