using System;
using System.Threading.Tasks;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;

namespace Game.Net
{
    /// <summary>
    /// Playing over the internet with nothing to set up: Unity Relay hands the
    /// host a short code, and anyone who types it is connected through Unity's
    /// servers (encrypted; no open ports, no addresses shared).
    ///
    /// Needs the project linked to Unity Cloud (Edit ▸ Project Settings ▸
    /// Services) with Relay and Authentication switched on. Players sign in
    /// anonymously — no account, nothing to type. If any of it fails the LAN
    /// still works; the errors here are worded to be shown to the player.
    /// </summary>
    public static class RelayRoom
    {
        /// <summary>Connections to reserve. One guest plays; the spares are for
        /// their rejoin while the relay still counts the dropped one.</summary>
        private const int ReservedConnections = 4;
        private const string Encrypted = "dtls";
        private const int MinCodeLength = 6, MaxCodeLength = 12;

        private static Task _signIn;

        /// <summary>Opens the internet side of a room. Main thread.</summary>
        public static async Task<(RelayListener listener, string code)> HostAsync(int maxMessageBytes)
        {
            try
            {
                await SignIn();
                Allocation allocation = await RelayService.Instance.CreateAllocationAsync(ReservedConnections);
                // Connect before asking for the code: an allocation nobody uses expires in seconds.
                var listener = RelayDriver.Listen(allocation.ToRelayServerData(Encrypted), maxMessageBytes);
                try
                {
                    return (listener, await RelayService.Instance.GetJoinCodeAsync(allocation.AllocationId));
                }
                catch
                {
                    listener.Dispose();
                    throw;
                }
            }
            catch (Exception e)
            {
                throw Readable(e);
            }
        }

        /// <summary>Dials the room with this code. Works again with the same code
        /// after a drop, for as long as the host is there. Main thread.</summary>
        public static async Task<INetLink> JoinAsync(string code)
        {
            try
            {
                await SignIn();
                JoinAllocation allocation = await RelayService.Instance.JoinAllocationAsync(code);
                return await RelayDriver.Connect(allocation.ToRelayServerData(Encrypted));
            }
            catch (Exception e)
            {
                throw Readable(e);
            }
        }

        /// <summary>What the player typed, as a code: upper case, without spaces or
        /// dashes. Null if it can't be one (an address, a computer name).</summary>
        public static string CleanCode(string text)
        {
            string code = (text ?? "").Replace(" ", "").Replace("-", "").ToUpperInvariant();
            if (code.Length < MinCodeLength || code.Length > MaxCodeLength) return null;
            foreach (char c in code)
                if (!((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))) return null;
            return code == "LOCALHOST" ? null : code;
        }

        private static Task SignIn()
        {
            // Shared by everyone waiting on it; started over if the last try failed.
            if (_signIn == null || _signIn.IsFaulted || _signIn.IsCanceled) _signIn = SignInOnce();
            return AuthenticatedOrRetry();
        }

        private static async Task AuthenticatedOrRetry()
        {
            await _signIn;
            if (!AuthenticationService.Instance.IsSignedIn) await (_signIn = SignInOnce());   // the session ran out
        }

        private static async Task SignInOnce()
        {
            if (UnityServices.State != ServicesInitializationState.Initialized) await UnityServices.InitializeAsync();
            if (!AuthenticationService.Instance.IsSignedIn) await AuthenticationService.Instance.SignInAnonymouslyAsync();
        }

        private static Exception Readable(Exception e)
        {
            UnityEngine.Debug.LogWarning($"Relay: {e}");
            if (e is RelayServiceException relay)
            {
                switch (relay.Reason)
                {
                    case RelayExceptionReason.JoinCodeNotFound:
                    case RelayExceptionReason.AllocationNotFound:
                    case RelayExceptionReason.EntityNotFound:
                    case RelayExceptionReason.InvalidRequest:
                        return new RoomNotFoundException();
                }
            }
            if (e is RequestFailedException || e is ServicesInitializationException)
                return new Exception("couldn't reach the online service — check your internet connection", e);
            return e;
        }
    }

    /// <summary>The code is wrong, or its room has closed: trying again won't help.</summary>
    public class RoomNotFoundException : Exception
    {
        public RoomNotFoundException() : base("No open room has that code — check it, or ask your friend for a new one.") { }
    }
}
