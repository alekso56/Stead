# Run the relay

The relay connects the RemoteHelp (Host) and Bridge apps. In production, the relay and the Cloudflare connector (`cloudflared`) both run in Docker on a server you own, such as a NAS. The connector calls out to Cloudflare, so no router port is opened. Cloudflare provides the public HTTPS certificate and can see when devices connect. The content exchanged between RemoteHelp and the Bridge stays encrypted end to end.

The commands below run from PowerShell on a Windows PC in this project's folder, using a Docker context that points at your server. Replace these placeholders:

| Placeholder | Meaning |
| --- | --- |
| `my-server` | Your Docker context name (`docker context ls`) |
| `192.168.1.20` | Your server's address on the home network |
| `example.com` | Your domain on Cloudflare |
| `POOL` | The storage pool or folder on your server for the token and release files |

Start with the home network test. Manual commands like these are fine for testing; for production, build the relay image once and set `RELAY_IMAGE` to it so every start uses the same image.

## 1. Test on the home network

1. The LAN test uses its own Compose project, `rmb-relay-lan`, to keep it separate from production.

2. Make a settings file for the test and open it.

   ```powershell
   $lanEnv = Join-Path $env:TEMP 'rmb-relay-lan.env'
   Copy-Item deploy/relay/.env.example $lanEnv
   notepad $lanEnv
   ```

3. Set these three lines. Save and close the file. Leave the other settings as they are.

   ```dotenv
   RELAY_PUBLIC_HOST=192.168.1.20
   CLOUDFLARE_TUNNEL_TOKEN_FILE=/dev/null
   RELAY_LAN_PORT=18480
   ```

   If production is already running on the server, also set `RELAY_INTERNAL_SUBNET=172.30.222.0/28` in the test settings file. Two copies of the relay need different private network ranges.

   LAN mode needs `CLOUDFLARE_TUNNEL_TOKEN_FILE=/dev/null` because Compose checks the settings for both modes. Only the relay starts in LAN mode. It publishes port `18480` on the server for the test. Keep the port closed on your router.

4. Start the relay and check that it works. The response should show `status` as `ok`.

   ```powershell
   docker --context my-server compose -p rmb-relay-lan --env-file $lanEnv -f deploy/relay/compose.yaml -f deploy/relay/compose.lan.yaml up -d --build --wait
   docker --context my-server compose -p rmb-relay-lan --env-file $lanEnv -f deploy/relay/compose.yaml -f deploy/relay/compose.lan.yaml ps
   Invoke-RestMethod http://192.168.1.20:18480/healthz
   ```

   To view the last 50 log lines, run this command.

   ```powershell
   docker --context my-server compose -p rmb-relay-lan --env-file $lanEnv -f deploy/relay/compose.yaml -f deploy/relay/compose.lan.yaml logs --tail 50
   ```

   For apps that talk to this test relay, build them with `RELAY_PUBLIC_HOST=192.168.1.20:18480` and `RELAY_ALLOW_INSECURE=1` in `build/client.env`.

5. Stop the test when you finish. Do this before switching to production.

   ```powershell
   docker --context my-server compose -p rmb-relay-lan --env-file $lanEnv -f deploy/relay/compose.yaml -f deploy/relay/compose.lan.yaml down
   ```

## 2. Put your domain on Cloudflare

The tunnel needs a domain whose DNS is managed by Cloudflare. If your domain isn't there yet, add it and import its DNS records. [Cloudflare guide to adding a domain](https://developers.cloudflare.com/fundamentals/manage-domains/add-site/)

**Before switching nameservers, compare the imported records with the ones at your current DNS provider**, especially mail (MX, SPF, DKIM) and website records. Switching nameservers affects the whole domain, including mail and any website. [Cloudflare guide to switching nameservers](https://developers.cloudflare.com/dns/zone-setups/full-setup/setup/)

## 3. Create the tunnel and save its token

1. In the Cloudflare dashboard, open **Networking → Tunnels**. Choose **Create a tunnel**, name it `rmb-relay`, and save it. Open the tunnel's **Routes** tab and choose **Add route → Published application**. Set the subdomain to `relay` and the domain to `example.com`. Set the service URL to `http://relay:8080` and add the route. [Cloudflare guide to creating a tunnel and route](https://developers.cloudflare.com/cloudflare-one/networks/connectors/cloudflare-tunnel/get-started/create-remote-tunnel/)

2. On the tunnel's **Overview** tab, choose **Add a replica** to show the installation command. Find the token in that command. Use only the token, which starts with `eyJ`. Leave the installation command unrun. Never paste the token into the settings file or a chat. [Cloudflare guide to finding the tunnel token](https://developers.cloudflare.com/cloudflare-one/networks/connectors/cloudflare-tunnel/configure-tunnels/remote-tunnel-permissions/#get-the-tunnel-token)

3. Open a shell on the server as an administrator. In the command below, replace `POOL` with your storage pool name. Choose a folder outside every network share. If your pool is itself shared, use a private location and edit `dir` to match.

   ```bash
   sudo bash -c '
   set -eu
   umask 077
   dir="/mnt/POOL/rmb-relay-secrets"
   install -d -m 0700 "$dir"
   read -r -s -p "Paste the tunnel token, then press Enter: " token
   printf "\n"
   if [ -z "$token" ]; then
     printf "%s\n" "The token is empty. Run the command again." >&2
     exit 1
   fi
   printf "%s" "$token" > "$dir/tunnel-token"
   unset token
   chown 65532:65532 "$dir/tunnel-token"
   chmod 0400 "$dir/tunnel-token"
   '
   ```

   Paste the token only when prompted, then press Enter. The token stays hidden and out of shell history. The file belongs to the connector's user (`65532:65532`) and only that user can read it under the file permissions (`0400`).

## 4. Start and check production

1. Run these commands the first time you set up production.

   ```powershell
   Copy-Item deploy/relay/.env.example deploy/relay/.env
   notepad deploy/relay/.env
   ```

2. Set `RELAY_PUBLIC_HOST=relay.example.com`. Set `CLOUDFLARE_TUNNEL_TOKEN_FILE` to the full server path you used to save the token, such as `/mnt/POOL/rmb-relay-secrets/tunnel-token`. Save and close the file. Leave the private subnet and pairing limits at their defaults unless you need to change them. The LAN port setting is used only in LAN mode. Never commit `deploy/relay/.env`.

3. Start production. Run `ps` again until both services show `healthy`. If a service fails to become healthy, check its logs.

   ```powershell
   docker --context my-server compose -p rmb-relay --env-file deploy/relay/.env -f deploy/relay/compose.yaml up -d --build
   docker --context my-server compose -p rmb-relay --env-file deploy/relay/.env -f deploy/relay/compose.yaml ps
   docker --context my-server compose -p rmb-relay --env-file deploy/relay/.env -f deploy/relay/compose.yaml logs --tail 50
   ```

4. From a phone on mobile data, open `https://relay.example.com/healthz`. The response should show `status` as `ok`.

5. To shut down both services, run the command below. It keeps the pairing data and update files.

   ```powershell
   docker --context my-server compose -p rmb-relay --env-file deploy/relay/.env -f deploy/relay/compose.yaml down
   ```

## 5. Load signed updates

The apps update themselves from `https://relay.example.com/updates/host/` and `/updates/bridge/`. They accept only releases signed with the key whose public half was built into them (`UPDATE_PUBLIC_KEY` in `build/client.env`). `src/Rmb.ReleaseTool` creates the key and signs releases.

1. Follow section 4 to start production once. Docker creates the `rmb-relay_relay-updates` volume that step 3 uses.

2. Copy the signed release files onto the server. In a staging folder, put the RemoteHelp files in `host` and the Bridge files in `bridge`. Each folder needs `release-manifest.json`, `releases.win.json`, and the `.nupkg` packages listed in its feed. Keep the original file names.

3. Run the following in the server's shell. Replace `/mnt/POOL/rmb-release-staging` with the full path of your staging folder. The command copies the packages before publishing the files that announce the update.

   ```bash
   sudo bash -c '
   set -eu
   staging="/mnt/POOL/rmb-release-staging"
   volume=$(docker volume inspect --format "{{ .Mountpoint }}" rmb-relay_relay-updates)
   for product in host bridge; do
     source="$staging/$product"
     target="$volume/$product"
     install -d -m 0755 "$target"
     install -m 0644 -- "$source"/*.nupkg "$target/"
     for file in release-manifest.json releases.win.json; do
       install -m 0644 -- "$source/$file" "$target/.$file.new"
       mv -f -- "$target/.$file.new" "$target/$file"
     done
   done
   '
   ```

4. Check that both feeds open at `https://relay.example.com/updates/host/releases.win.json` and `https://relay.example.com/updates/bridge/releases.win.json`.

## 6. Turn off public access quickly

1. Run this command. It stops the Cloudflare connector and leaves the relay running.

   ```powershell
   docker --context my-server compose -p rmb-relay --env-file deploy/relay/.env -f deploy/relay/compose.yaml stop cloudflared
   ```

2. To remove public access permanently, delete the `rmb-relay` tunnel in Cloudflare under **Networking → Tunnels**. If Cloudflare reports active connections, stop the connector first.
