RadialLauncher - Ashen
======================

If Windows SmartScreen blocks this, install the included certificate first:

1. Double-click "Ashen.cer"
2. Click "Install Certificate"
3. Choose "Local Machine" (requires admin) and click Next
4. Select "Place all certificates in the following store"
5. Click Browse and choose "Trusted Root Certification Authorities"
6. Click Next, then Finish, then Yes on the security warning
7. Run RadialLauncher.exe normally

The .cer file contains only the PUBLIC key - it cannot be used to sign
anything. It simply tells Windows to trust apps signed by "Ashen".
