<p align="center"><img src="assets/discord-for-all.png" width="150" alt="Red controller with a white crescent and star"></p>

<h1 align="center">Discord for All</h1>

One desktop shortcut for Discord Stable on Windows. The launcher automatically tries different connection methods if Discord gets stuck on **Update Failed** or voice signaling fails during the initial TLS handshake.

**[Download DiscordForAll.exe](https://github.com/h0ick/discord-for-all/releases/latest/download/DiscordForAll.exe)** · [Releases and checksums](https://github.com/h0ick/discord-for-all/releases)

## Get started

1. Install the [Discord desktop app](https://discord.com/download) for Windows if needed.
2. Right-click Discord in the system tray and choose **Quit Discord**. Closing the window can leave it running.
3. Open **DiscordForAll.exe** from Downloads. It installs a per-user copy, creates one **Discord for All** desktop shortcut and launches Discord.
4. Use **Discord for All** from now on. You can delete the original download.

Windows 10 or 11 with .NET Framework 4.8 is recommended. The launcher works without administrator privileges, drivers, Python, a VPN or a NextDNS account. You do not need to change your Windows DNS settings. Dialogs follow the Windows language and support English and Turkish.

**Upgrading from Discord Local?** Run the new download once. It replaces the previous launcher shortcut. The release also includes the same file under the old name for existing download links. You only need one copy.

The download is unsigned. Windows may display a publisher warning. Verify the SHA-256 digest on the [release page](https://github.com/h0ick/discord-for-all/releases/latest) or build the source yourself.

## What it does

- Starts the newest installed Discord Stable version with a local proxy on a random loopback port. The relay accepts HTTPS connections for listed Discord domains and additional TLS ports for Discord voice signaling.
- For a complete first TLS ClientHello, tries four approaches as needed. It can split the handshake into TLS records, use separate TCP writes, combine both methods or send it unchanged. The first method that receives a ServerHello is tried first for that hostname and port during this session.
- Retries only before returning any server data to Discord. It never replays application messages. Discord still verifies the certificate. The launcher does not decrypt traffic, install certificates or record messages.
- Uses Windows DNS first. If the lookup fails, takes more than 2.5 seconds, returns only unusable addresses, or the first connection attempt fails, it sends that Discord hostname to [Cloudflare DNS over HTTPS](https://developers.cloudflare.com/1.1.1.1/encryption/dns-over-https/make-api-requests/dns-json/) for an IPv4 lookup using 1.1.1.1 with 1.0.0.1 as backup. It can also try another returned IP address. That fallback can disclose the queried hostname to Cloudflare.
- Passes a proxy configuration to Discord's embedded browser and proxy environment variables to the Discord process for its updater. It leaves the Windows proxy, DNS settings, startup entries and game routing unchanged. Voice media over UDP stays on the original network path.
- Exits when the Discord process it started exits. The launcher has no account system or telemetry.

## Troubleshooting

| Symptom | Try this |
| --- | --- |
| Discord is already running | Fully quit it from the system tray, then select **Retry**. If Discord opens at sign-in, turn off **Open Discord** in Discord's Windows settings. |
| Discord is missing | Install the standard desktop version under your Windows account. PTB, Canary and custom install paths are unsupported. |
| Discord restarted after an update | Fully quit Discord and open **DiscordForAll.exe** again. |
| Voice still fails | Check that Discord can use UDP on your network. This launcher addresses signaling and cannot fix blocked UDP, IP-level restrictions or every network filter. |
| A connection still fails | Try a different network to isolate DNS or routing issues. Check [Discord Status](https://discordstatus.com/) for service incidents. |

To update, quit Discord and run the latest download. To uninstall, quit Discord and delete the **Discord for All** shortcut and `%LOCALAPPDATA%\Programs\Discord for All` folder. The original Discord installation stays in place.

## Build and test

From a Windows command prompt in the source folder, run

```bat
build.cmd
build.cmd test
build.cmd test --online
```

The build uses the .NET Framework C# compiler included with supported Windows installations. It downloads no dependencies. The executable is written to `dist\DiscordForAll.exe`. Run it with `--install-only` to install the shortcut without starting Discord.

Offline checks cover shortcut creation, repeat installation, shortcut repair, version detection with a temporary mock client, proxy scoping, DNS response filtering, voice ports and TLS record boundaries. Local test servers simulate connection drops and TLS alerts to exercise automatic recovery. The optional online checks also open verified TLS connections to `updates.discord.com` and `discord.com`. Neither test mode starts your real Discord client.

Discord for All is an independent project. It is not affiliated with or endorsed by Discord.
