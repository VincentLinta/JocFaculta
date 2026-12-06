# Networking decision record

## Versions
- Unity 6000.6.8f1 (`ProjectSettings/ProjectVersion.txt`)
- Netcode for GameObjects 2.14.0, Unity Transport 2.6.0 (`Packages/packages-lock.json`)
- Multiplayer Services 2.5.1 (sessions with Relay), Multiplayer Play Mode 3.0.0

## Requirements (from the request)
- Online co-op against the AI clown, 2-4 players.
- Hosted by one of the players; join with a code.
- A caught player only watches; the last player alive wins.
- Trusted friends: not ranked or cheat-sensitive. Nothing needs instant own-movement prediction (click-to-walk on tiles).

## Decisions
- **Topology:** listen server (one player hosts), because the game is short, trusted and needs no server hosting.
- **Stack:** NGO, because no prediction, rollback or lag compensation is needed and the game is GameObject-based.
- **Session:** `CreateSessionAsync` with `WithRelayNetwork()` (works across home networks) and `JoinSessionByCodeAsync`.
  The default network handler starts the NGO host/client. `NetSession.cs` owns this.
- **Solo** runs as a local host on 127.0.0.1 (one code path for both).

## Authority
- The host runs all the rules: rounds, timers, the clown AI, hiding spot claims, cabinet contents, cards that touch the clown, the car, catches and the match end.
- Each player moves their own character (owner `NetworkTransform`) and writes their own tile, flags, spot and held card.
- Requests that two players could race for (entering a spot, searching a cabinet, placing a decoy) go to the host by RPC, and it answers yes or no.
- `MatchNet` carries the shared state from the host to the others each frame (game phase, clown, spots, cabinets, car). One-off events (sounds, messages, police scene, coin flip, catches) are RPCs.
- Every machine builds the same house from a seed the host sends when the match starts.

## Lifecycle
- Slots (color) are assigned by the host on join; each player shows the name typed on the main menu (owner NetworkVariable, "Player N" when empty). Joining is refused when the game is full (4) or a match is running.
- Play again: the host reloads the scene for everyone and starts the next match with the players still connected, without the lobby.
- If the host leaves, the session ends for everyone and they return to the menu. There is no host migration.

## Verified
In Multiplayer Play Mode, with the main Editor hosting over Relay and one clone joining by code:
- the same layout on both machines
- the cabinet search goes through the host
- the hiding phase waits for both players
- round 1 ends with the police and round 2 starts
- an exposed player is caught, and the other wins on both screens
- play again starts a new match straight away, and both players can move
- the names and the colored arrows over hidden teammates show on both screens

Both consoles showed zero errors.
Not tested: added latency, three or four players, and disconnecting in the middle of a match.
