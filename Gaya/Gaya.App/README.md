# Gaya application

The `gaya` executable: a Guinevere window around `Gaya.Host`. `gaya <folder|file|solution>` opens a folder as the workspace, a file as a document, or a solution or project file's folder, and `--project <path>` is the same target. Plugins come from the compiled-in shell plugin (`Gaya.Host.GayaShellPlugin`: document tabs, Save, Undo, Exit, recent folders) and from the bricks installed under `~/.gaya/studio`; an editor brick such as the text editor is what makes a file editable.

Options: `--log-level <level>` sets the console log level. `--dump <file.png> [WxH]` renders one workbench frame without a window and exits. `--script <file.json>` plays a Guinevere input script against the workbench and exits with 0 when it passed.

Use **Sign In** at the top right to open the MASS4 account service in your default browser. Return to Gaya after you sign in. The **Account** menu shows your profile and lets you manage your account or sign out of Gaya. Gaya keeps the session in memory in the current window. Your default browser manages its own MASS4 session.

An idle window wakes on input, on settings, workspace, document and task changes, and on a 500 ms heartbeat, so background updates from bricks appear without input. Closing the window runs the Exit command, which asks about documents with unsaved edits before it lets the window close.

The executable is not a Turian profile: it loads no engine, and it has no crash-recovery guard, worker routing or CJK font pack.
