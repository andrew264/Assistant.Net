using System.Collections.Concurrent;
using Assistant.Net.Services.Features.Logic;
using Microsoft.Extensions.Logging;

namespace Assistant.Net.Services.Features;

public class PollService(ILogger<PollService> logger)
{
    private static readonly TimeSpan VotingSessionTimeout = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<ulong, EloRatingSystem> _activePolls = new();
    private readonly Dictionary<ulong, UserVotingState> _userVotingStates = new();
    private readonly Lock _votingLock = new();

    // Poll Management
    public bool TryGetPoll(ulong channelId, out EloRatingSystem? poll) => _activePolls.TryGetValue(channelId, out poll);

    public bool CreatePoll(ulong channelId, ulong creatorId, string title, List<string> candidates,
        out EloRatingSystem? poll, out string? errorMessage)
    {
        if (_activePolls.TryGetValue(channelId, out var existingPoll))
        {
            poll = existingPoll;
            errorMessage =
                $"There is already an active poll ('{poll.Title}') in this channel, created by <@{poll.CreatorId}>. Use `/poll results` to finish it first.";
            return false;
        }

        try
        {
            poll = new EloRatingSystem(candidates, creatorId, title);
            if (!_activePolls.TryAdd(channelId, poll))
            {
                errorMessage = "Failed to create poll due to a conflict. Please try again.";
                logger.LogWarning("Failed to add poll for Channel {ChannelId} due to race condition.", channelId);
                return false;
            }

            errorMessage = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            poll = null;
            errorMessage = $"Error creating poll: {ex.Message}";
            return false;
        }
    }

    public bool TryEndPoll(ulong channelId, out EloRatingSystem? poll)
    {
        lock (_votingLock)
        {
            if (!_activePolls.TryRemove(channelId, out poll)) return false;

            var sessionUsers = _userVotingStates.Values
                .Where(state => state.ChannelId == channelId)
                .Select(state => state.UserId)
                .ToList();
            foreach (var userId in sessionUsers) _userVotingStates.Remove(userId);

            return true;
        }
    }

    public UserVotingState? StartVotingSession(ulong userId, ulong channelId, EloRatingSystem poll,
        out string? errorMessage)
    {
        lock (_votingLock)
        {
            if (!_activePolls.TryGetValue(channelId, out var activePoll) || activePoll != poll)
            {
                errorMessage = "The poll has ended.";
                return null;
            }

            if (poll.HasVotedBefore(userId))
            {
                errorMessage = "You have already cast your votes for this poll!";
                return null;
            }

            var now = TimeProvider.System.GetTimestamp();
            var expiredUsers = _userVotingStates.Values
                .Where(state => HasExpired(state, now))
                .Select(state => state.UserId)
                .ToList();
            foreach (var expiredUser in expiredUsers) _userVotingStates.Remove(expiredUser);

            if (_userVotingStates.ContainsKey(userId))
            {
                errorMessage =
                    "You have an ongoing voting session. Finish it or use `/poll vote` again after five minutes of inactivity.";
                return null;
            }

            var userState = new UserVotingState(userId, channelId, poll.GetShuffledCandidatePairings());
            _userVotingStates.Add(userId, userState);
            errorMessage = null;
            return userState;
        }
    }

    public bool TryAdvanceVotingSession(ulong userId, ulong channelId, Guid sessionId, int pairIndex,
        bool? preferFirstCandidate, out UserVotingState? userState, out EloRatingSystem? poll)
    {
        lock (_votingLock)
        {
            poll = null;
            if (!_userVotingStates.TryGetValue(userId, out userState)) return false;

            var now = TimeProvider.System.GetTimestamp();
            if (HasExpired(userState, now))
            {
                _userVotingStates.Remove(userId);
                return false;
            }

            if (userState.SessionId != sessionId || userState.ChannelId != channelId ||
                userState.CurrentPairIndex != pairIndex || userState.GetCurrentPair() is not { } pair ||
                !_activePolls.TryGetValue(channelId, out poll))
                return false;

            if (preferFirstCandidate is { } preferFirst)
                userState.Votes.Add(preferFirst ? pair : (pair.Candidate2, pair.Candidate1));

            userState.CurrentPairIndex++;
            userState.LastActivity = now;

            if (userState.IsVotingComplete)
            {
                foreach (var (winner, loser) in userState.Votes) poll.UpdateRatings(winner, loser);
                poll.AddVoter(userId);
                _userVotingStates.Remove(userId);
            }

            return true;
        }
    }

    private static bool HasExpired(UserVotingState state, long now) =>
        TimeProvider.System.GetElapsedTime(state.LastActivity, now) >= VotingSessionTimeout;
}