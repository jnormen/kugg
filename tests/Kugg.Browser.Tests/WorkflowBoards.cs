
namespace Kugg.Browser.Tests;

internal static class WorkflowBoards
{
    private static void WriteSkill(string folder, string id, string content)
    {
        var dir = Path.Combine(folder, "skills", id.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), content);
    }

    public static void Guarded(string folder)
    {
        File.WriteAllText(Path.Combine(folder, "board.yaml"), """
            id: guarded
            name: Guarded
            start: read
            maxVisits: 3
            columns:
              - name: Work
                steps: [./steps/read.yaml, ./steps/make.yaml, ./steps/loop.yaml]
                triggers: [mcp, dashboard]
              - name: Waiting
                states: [needs-human, failed, stopped]
              - name: Finished
                states: [done, rejected]
            """ + "\n");
        WriteSkill(folder, "reader", """
            ---
            name: Reader
            access: read-only
            ---
            Read the card.
            """ + "\n");
        WriteSkill(folder, "experts/reader", """
            ---
            name: Reader
            access: read-only
            ---
            Read the card and advise the owner.
            """ + "\n");
        WriteSkill(folder, "maker", """
            ---
            name: Maker
            access: write
            ---
            Make the change.
            """ + "\n");
        File.WriteAllText(Path.Combine(folder, "steps/read.yaml"), """
            id: read
            name: Read
            agents:
              - id: reader
                name: Reader
                access: read-only
                skill: reader
            routes:
              - outcome: GO
                when: Ready.
                to: make
              - outcome: STOP
                when: Not ready.
                to: done
            """ + "\n");
        File.WriteAllText(Path.Combine(folder, "steps/make.yaml"), """
            id: make
            name: Make
            execution: sequential
            agents:
              - id: maker
                access: write
                skill: maker
              - id: commit
                skill: workflow/git-commit
            routes:
              - outcome: completed
                to: loop
            """ + "\n");
        File.WriteAllText(Path.Combine(folder, "steps/loop.yaml"), """
            id: loop
            name: Loop
            agents:
              - id: looper
                skill: reader
            routes:
              - outcome: completed
                to: loop
            """ + "\n");
    }

    public static void Slow(string folder)
    {
        File.WriteAllText(Path.Combine(folder, "steps/act.yaml"), """
            id: act
            name: Slow work
            agents:
              - id: slow
                skill: code
            routes:
              - outcome: completed
                to: done
            """ + "\n");
    }

    public static void Circler(string folder)
    {
        File.WriteAllText(Path.Combine(folder, "steps/act.yaml"), """
            id: act
            name: Circling work
            agents:
              - id: circler
                skill: code
            routes:
              - outcome: completed
                to: done
            """ + "\n");
    }

    public static void BranchChecks(string folder)
    {
        WriteSkill(folder, "probe", """
            ---
            name: Probe
            description: Verify the card branch exists.
            ---
            Check whether the card branch exists and report GREEN or RED.
            """ + "\n");
        WriteSkill(folder, "broken", """
            ---
            name: Broken
            description: Check a missing branch.
            ---
            Check whether refs/heads/no-such-branch exists and report GREEN or RED.
            """ + "\n");
        File.WriteAllText(Path.Combine(folder, "board.yaml"), """
            id: stoppable
            name: stoppable
            start: ask
            columns:
              - name: Work
                steps: [./steps/ask.yaml, ./steps/probe.yaml, ./steps/broken.yaml]
                triggers: [mcp, dashboard]
              - name: Waiting
                states: [needs-human, failed, stopped]
              - name: Finished
                states: [done, rejected]
            """ + "\n");
        File.WriteAllText(Path.Combine(folder, "steps/ask.yaml"), """
            id: ask
            name: Ask
            agents:
              - id: asker
                skill: code
            routes:
              - outcome: completed
                to: probe
            """ + "\n");
        File.WriteAllText(Path.Combine(folder, "steps/probe.yaml"), """
            id: probe
            name: Probe
            agents:
              - id: probe
                skill: probe
            routes:
              - outcome: GREEN
                when: The branch exists.
                to: broken
              - outcome: RED
                when: The branch is missing.
                to: rejected
            """ + "\n");
        File.WriteAllText(Path.Combine(folder, "steps/broken.yaml"), """
            id: broken
            name: Broken
            agents:
              - id: broken
                skill: broken
            routes:
              - outcome: GREEN
                when: The branch exists.
                to: rejected
              - outcome: RED
                when: The branch is missing.
                to: done
            """ + "\n");
    }

    public static void Neighbor(string folder)
    {
        WriteSkill(folder, "code", "Read the card and report what you did.\n");
        File.WriteAllText(Path.Combine(folder, "board.yaml"), """
            id: neighbor
            name: Neighbor
            start: read
            columns:
              - name: Ask the neighbor
                steps: [./steps/read.yaml]
                triggers: [mcp, dashboard]
              - name: Finished
                states: [done, needs-human, failed, stopped, rejected]
            """ + "\n");
        File.WriteAllText(Path.Combine(folder, "steps/read.yaml"), """
            id: read
            name: Read
            execution: sequential
            agents:
              - id: first
                skill: code
              - id: second
                skill: code
                models: [unavailable, available]
            routes:
              - outcome: completed
                to: done
            """ + "\n");
    }

    public static void Transfer(string folder, string key, string destination, string question)
    {
        WriteSkill(folder, "code", "Read the card and report what you did.\n");
        File.WriteAllText(Path.Combine(folder, "board.yaml"), $"""
            id: {key}
            name: {key}
            start: act
            columns:
              - name: Work
                steps: [./steps/act.yaml]
                triggers: [mcp, dashboard]
              - name: Waiting
                states: [needs-human, failed, stopped]
              - name: Finished
                states: [done, rejected]
            """ + "\n");
        File.WriteAllText(Path.Combine(folder, "steps/act.yaml"), $$"""
            id: act
            name: {{key}} action
            agents:
              - id: handoff-agent
                skill: code
            routes:
              - outcome: completed
                to: {{destination}}
                approval: {mode: always, question: '{{question}}', onRework: act}
            """ + "\n");
    }
}
