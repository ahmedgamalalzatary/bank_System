using Bank.DAL.Configration.BaseConfigrations;
using Bank.DAL.Models.SystemModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Bank.DAL.Configration.SystemConfigrations;

public class LiveSessionTraceConfiguration : BaseEntityLongConfiguration<LiveSessionTrace>
{
    public override void Configure(EntityTypeBuilder<LiveSessionTrace> builder)
    {
        base.Configure(builder);

        builder.ToTable("live_session_traces");

        builder.Property(x => x.CheckSessionId).HasColumnName("check_session_id").IsRequired();
        builder.Property(x => x.At).HasColumnName("at").IsRequired();
        builder.Property(x => x.Source).HasColumnName("source").HasMaxLength(10).IsRequired();
        builder.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(40).IsRequired();
        builder.Property(x => x.Data).HasColumnName("data").HasColumnType("jsonb");

        builder.HasIndex(x => new { x.CheckSessionId, x.At });
        builder.HasIndex(x => x.At);

        builder.HasOne(x => x.CheckSession)
            .WithMany()
            .HasForeignKey(x => x.CheckSessionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
