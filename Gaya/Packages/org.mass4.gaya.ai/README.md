# Agent

Chat with the coding agents installed on your computer: Claude Code, Codex, OpenCode, Gemini CLI, GitHub Copilot and any agent that speaks the Agent Client Protocol (ACP). Each agent keeps its own sign-in, tools and settings; nothing is started until you open the panel.

Open it with **Agent: Show Chat**. It sits on the right.

## Writing

- **Ctrl+Enter** sends and **Enter** starts a new line; a setting swaps this, so that **Enter** sends and **Shift+Enter** starts a new line. **Up** in an empty box brings your last message back.
- While the agent works you can keep sending; messages queue up and can be removed. **Stop** ends the answer.
- Attach files with the paperclip, **Agent: Attach Current File**, or type `@` and part of a file name.
- The button with the provider's logo opens one dialog for the model and its reasoning level. Starred models of all providers are at the top. A chat stays with its agent, so picking another agent's model starts a new chat.
- The button with the lock is the mode: what the agent may do without asking you. **Ask** asks before every edit and command; the tooltips of the menu explain the others.

## Chats

The **Chats** button lists every chat by project, the open project first, and a new chat shows the same list; click one to go on with it. Keep what is in progress under **Active** and move finished work to **Settled**. Rename from the context menu. When you open another project, the panel leaves the chat of the one before, which keeps running.

**History** lists the chats of the open project that you had with the same agents elsewhere, for example with `claude` or `codex` in a terminal. Open one to read it; the first message you send moves it to **Active**. A chat of the panel that went on elsewhere shows what was said there.

The bin deletes a chat for good, after a question. The copy that the agent keeps is deleted too, so the chat is also gone from its own program.

## Approvals

When an agent wants to run a command or change a file, a card shows exactly what, with the choices the agent offers. Only a click on a choice answers it.

## Usage

Plan limits (when the agent reports them), and tokens and cost by agent, model or day. On a subscription the cost is an estimate at API prices.

## Settings

Everything is in the **AI** category:

- **Disable AI** starts no agent, sends nothing and stops what runs. Set it for yourself or for one project; a project cannot turn AI on again when you turned it off.
- The key that sends, Markdown formatting in the message box, and time, tokens and cost below each answer. The last two are off by default.
- **Providers**: each one shows its version, account and state. Unfold it to sign in or out, set the program path, launch arguments, configuration folder and environment variables, and to star, hide or add models.
- **Add provider** adds the Anthropic, OpenAI and OpenRouter APIs, Ollama, LM Studio, any OpenAI-compatible server or an ACP agent. An API key is never stored: you name the environment variable that holds it.
- The order of the favorite models, and the mode new chats start in. The mode is chosen by name and applies to every agent that has it.

Providers belong to your own settings, so a project cannot change a program, an address or a key.

## For developers

Claude Code is reached through its stream-JSON control protocol, Codex through `codex app-server`, the others through ACP. Other packages add agents with `IAgentProviderSource`. Conversations and usage are JSON files in `ai`, beside the user settings. Live tests against the installed agents send no prompt and run only with `GAYA_AI_LIVE=1`; the ones that read the agents' history need `GAYA_AI_LIVE_FOLDER`. An agent offers its history through `IAgentProvider.History`.
