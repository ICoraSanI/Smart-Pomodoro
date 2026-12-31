using Dapper;

namespace Pomodoro;

public record Work
{
    public long Id { get; init; }
    public string Title { get; init; } = "";
    public string Kind { get; init; } = "Task";
    public long Parent { get; init; }
    public string Subject { get; init; } = "";
    public string Project { get; init; } = "";
    public string Due { get; init; } = "";
    public int Priority { get; init; } = 1;
    public string Tags { get; init; } = "";
    public string Recurrence { get; init; } = "None";
    public string Status { get; init; } = "To do";
    public int Estimate { get; init; } = 25;
    public int Credit { get; init; }
    public double Actual { get; init; }
    public override string ToString() => Title;
    public Work Attribution(Work[] items)
    {
        var current = this;
        string subject = Subject, project = Project;
        while (true)
        {
            if (subject == "" && current.Kind is "Course" or "Subject") subject = current.Title;
            if (project == "" && current.Kind == "Project") project = current.Title;
            if (current.Parent == 0 || items.FirstOrDefault(x => x.Id == current.Parent) is not Work parent) break;
            current = parent;
        }
        return this with { Subject = subject, Project = project };
    }

    public static Task<Work[]> Load(Database store) => store.Read(db => db.Query<Work>("""
        select w.*,w.credit+coalesce((select sum(focus)/60000.0 from runs where taskId=w.id),0.0) as Actual
        from work w order by priority desc,id desc
        """).ToArray());

    public Task Save(Database store) => store.Write(db =>
    {
        if (string.IsNullOrWhiteSpace(Title) || Parent != 0 && Parent == Id)
            throw new InvalidDataException("Enter a title and choose a different parent.");
        if (Parent != 0 && db.ExecuteScalar<int>("""
            with recursive ancestors(id) as (select @Parent union select parent from work join ancestors using(id))
            select count(*) from ancestors where id=@Id and id!=0
            """, this) > 0) throw new InvalidDataException("Circular parent relationship.");
        var previous = db.ExecuteScalar<string>("select status from work where id=@Id", this);
        db.Execute("""
            insert or replace into work values(nullif(@Id,0),@Title,@Kind,@Parent,@Subject,@Project,
            @Due,@Priority,@Tags,@Recurrence,@Status,@Estimate,@Credit)
            """, this);
        if (Status == "Done" && previous != "Done" && Recurrence != "None")
        {
            var due = Due == "" ? DateTime.Today : DateTime.Parse(Due);
            var next = Recurrence switch
            {
                "Daily" => due.AddDays(1),
                "Weekly" => due.AddDays(7),
                _ => due.AddMonths(1)
            };
            db.Execute("""
                insert into work values(null,@Title,@Kind,@Parent,@Subject,@Project,
                @Due,@Priority,@Tags,@Recurrence,'To do',@Estimate,0)
                """, this with { Due = next.ToString("yyyy-MM-dd") });
        }
    });
}
