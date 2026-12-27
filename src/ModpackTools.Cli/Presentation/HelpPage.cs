using R3Cli;

namespace ModpackTools.Cli.Presentation;

internal static class HelpPage
{
    internal static IEnumerable<IComponent> Describe(HelpPresentation selected)
    {
        var catalogue = selected.Help;
        var entry = catalogue.Commands.FirstOrDefault(item => item.Name == selected.Topic);
        var heading = entry is null ? $"{catalogue.Product} {catalogue.Version}" : $"{catalogue.Invocation} {entry.Name}";
        var sections = new List<HelpSection>
        {
            new UsageSection((entry?.Usage ?? catalogue.Usage).Select(usage => new Command(usage)))
        };
        if (entry is null)
        {
            sections.Add(new SubcommandsSection(catalogue.Groups.Select(group =>
                new Section(group, catalogue.Commands.Where(item => item.Group == group)
                    .Select(item => new Field(item.Name, item.Summary))))));
        }
        else
        {
            var operations = entry.Items.Where(item => !item.Label.StartsWith('-')).ToArray();
            if (operations.Length != 0) sections.Add(new ParametersSection(Fields(operations)));
        }
        var options = (entry?.Items ?? []).Where(item => item.Label.StartsWith('-')).Concat(catalogue.GlobalItems);
        sections.Add(new OptionsSection(Fields(options)));
        if (entry?.Examples.Length > 0)
            sections.Add(new ExamplesSection(entry.Examples.Select(example => new Command(example))));
        var notes = entry?.Notes ?? catalogue.Notes;
        if (notes.Length != 0) sections.Add(new NotesSection(notes.Select(note => new Text(note))));
        return [new Title(heading), new Help(entry?.Description ?? catalogue.Description, sections)];
    }

    private static IEnumerable<IComponent> Fields(IEnumerable<HelpItem> items) =>
        items.Select(item => new Field(item.Label, item.Description));
}
