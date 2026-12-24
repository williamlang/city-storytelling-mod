namespace CityStoryMod.Storyteller
{
    // Builds the user prompt for a slash command on the API providers. Claude
    // Code expands /commands itself; here the file is inlined, so what it
    // would have substituted has to be substituted by the mod.
    public static class CommandPrompt
    {
        public static string Compose(string command, string arguments, string snapshotHint, string suffix = null)
        {
            string prompt = $"{command.Replace("$ARGUMENTS", arguments ?? "")}\n\n---\n\n{snapshotHint}";
            if (!string.IsNullOrWhiteSpace(suffix))
                prompt += $"\n\n---\n\n{suffix}";
            return prompt;
        }
    }
}
