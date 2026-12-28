# Security

Please do not write the details of a security problem in a public issue. If the [Security tab](https://github.com/ATLAS-XV/Rec-Koning/security) of this project shows **Report a vulnerability**, use that. If it does not, open an issue that says only that you found a security problem, without the details.

Only the newest version gets fixes. This is a hobby project, so there is no promised time for an answer.

Good to know:

- Rec-Koning runs with your ordinary rights, never asks for an administrator, and makes no connection to the internet.
- It records only while its window says RECORDING, and it has no way to start hidden or by itself.
- It writes only the recordings, in the folder you chose, and its settings, in `%LOCALAPPDATA%\Rec-Koning`.
- A file named `Rec-Koning.exe.config` next to the program is read by .NET itself before the program starts. If you find one that you did not put there, delete it.
