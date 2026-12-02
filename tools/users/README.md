# Manage users

Create a Bibliotheca user or recover access from the deployment host.
Use an interactive terminal and a backend image that includes the `users` CLI.
The database must already be initialized. Docker access to the deployment is
required for these commands.

## Create a user

```sh
docker compose -f docker-compose.app.yml exec -w /app bibliotheca \
  dotnet Bibliotheca.Backend.dll users create
```

Add `--first-only` to allow creation only when the database has no users.
Enter a username, display name, email and a password of at least 12
characters. Password input is hidden. The command creates the Favorites shelf
and prints the new account ID. To grant administrator access, use that ID in
`Authorization:AdministratorUserIds` and restart the API. Remove the bootstrap
code after creating the first user.

## Reset a password

Run the reset with the API stopped so that no concurrent sign-in can use or
rehash the old password. The one-off container uses the same database mount
and API user as the deployment.

```sh
docker compose -f docker-compose.app.yml stop bibliotheca
docker compose -f docker-compose.app.yml run --rm --no-deps -w /app \
  --entrypoint /app/Bibliotheca.Backend bibliotheca users reset-password
docker compose -f docker-compose.app.yml up -d --no-build --wait bibliotheca
```

Enter the existing username, then enter and confirm the replacement password.
The reset revokes the user's OpenIddict grants and tokens. The user must sign
in again. For a different Compose filename, replace `docker-compose.app.yml`
in these examples. Both commands return 0 on success, 1 on operational failure
and 2 for invalid usage. Run `dotnet Bibliotheca.Backend.dll users --help` for
a summary.
