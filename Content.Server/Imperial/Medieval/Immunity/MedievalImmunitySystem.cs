using System.Linq;
using Content.Server.BadSmell.Components;
using Content.Server.Imperial.Medieval.Plague;
using Content.Server.NeedSleep.Components;
using Content.Server.Popups;
using Content.Shared.Bed.Components;
using Content.Shared.Bed.Sleep;
using Content.Shared.Buckle.Components;
using Content.Shared.Examine;
using Content.Shared.Mobs.Systems;
using Content.Shared.Nutrition.Components;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Verbs;
using Robust.Shared.Timing;

namespace Content.Server.Imperial.Medieval.Immunity;

public sealed partial class MedievalImmunitySystem : EntitySystem
{
    [Dependency]
    private readonly HungerSystem _hunger = default!;
    [Dependency]
    private readonly IGameTiming _timing = default!;
    [Dependency]
    private readonly MobStateSystem _mobs = default!;
    [Dependency]
    private readonly PopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();
        InitializeReagents();
        SubscribeLocalEvent<MedievalImmunityComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<MedievalImmunityComponent, MapInitEvent>(OnMapInit,
            after: new[] { typeof(HungerSystem), typeof(ThirstSystem) });
        SubscribeLocalEvent<MedievalImmunityComponent, EntityUnpausedEvent>(OnUnpaused);
        SubscribeLocalEvent<MedievalImmunityComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<MedievalImmunityComponent, GetVerbsEvent<AlternativeVerb>>(OnGetVerbs);
    }

    private void OnInit(EntityUid uid, MedievalImmunityComponent comp, ComponentInit args)
        => comp.LastUpdate = _timing.CurTime;

    private void OnMapInit(EntityUid uid, MedievalImmunityComponent comp, MapInitEvent args)
    {
        comp.LastUpdate = _timing.CurTime;
        Refresh(uid, comp);
    }

    private void OnUnpaused(Entity<MedievalImmunityComponent> ent, ref EntityUnpausedEvent args)
    {
        ent.Comp.LastUpdate += args.PausedTime;
        ent.Comp.NextUpdate += args.PausedTime;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var query = EntityQueryEnumerator<MedievalImmunityComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (_timing.CurTime >= comp.NextUpdate)
                Refresh(uid, comp);
        }
    }

    public void Refresh(EntityUid uid, MedievalImmunityComponent comp)
    {
        var elapsed = _timing.CurTime - comp.LastUpdate;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        comp.LastUpdate = _timing.CurTime;
        comp.NextUpdate = _timing.CurTime + comp.UpdateInterval;
        if (_mobs.IsDead(uid))
        {
            comp.SleepDuration = TimeSpan.Zero;
            return;
        }

        comp.HungerFactor = TryComp<HungerComponent>(uid, out var hunger)
            ? Increasing(_hunger.GetHunger(hunger), comp.MinimumHunger) : 1f;
        comp.HydrationFactor = TryComp<ThirstComponent>(uid, out var thirst)
            ? Increasing(thirst.CurrentThirst, comp.MinimumHydration) : 1f;
        comp.RestFactor = TryComp<NeedSleepComponent>(uid, out var sleep) && sleep.Enabled
            ? Decreasing(sleep.SleepLevel, comp.MaximumSleepiness, sleep.MaxSleepLevel) : 1f;
        comp.CleanlinessFactor = TryComp<BadSmellComponent>(uid, out var smell)
            ? Decreasing(smell.SmellLevel, comp.MaximumSmell, smell.MaxSmellLevel) : 1f;
        comp.CleanlinessImmunity = comp.CleanlinessFactor * comp.Contribution;
        comp.BaseImmunity = (comp.HungerFactor + comp.HydrationFactor + comp.RestFactor + comp.CleanlinessFactor) * comp.Contribution;

        comp.RestedRemaining = comp.RestedRemaining > elapsed ? comp.RestedRemaining - elapsed : TimeSpan.Zero;
        var bedBonus = GetBedBonus(uid, comp, out var upgraded);
        var sleeping = bedBonus > 0 && HasComp<SleepingComponent>(uid);
        if (sleeping)
        {
            comp.SleepDuration += elapsed;
            if (comp.SleepDuration >= comp.MinimumSleepDuration)
            {
                comp.RestedRemaining = comp.RestedDuration;
                comp.CurrentRestedBonus = upgraded ? comp.UpgradedRestedBonus : comp.RestedBonus;
            }
        }
        else
            comp.SleepDuration = TimeSpan.Zero;

        var sleepingBonus = sleeping ? bedBonus * (comp.SleepingBedBonusMultiplier - 1f) : 0f;
        var restedBonus = comp.RestedRemaining > TimeSpan.Zero ? comp.CurrentRestedBonus : 0f;
        comp.RestImmunity = bedBonus + Math.Max(sleepingBonus, restedBonus);
        comp.FoodImmunity = GetFoodBonus(uid, comp, elapsed);
        var excess = Math.Max(0f, comp.BaseImmunity + comp.RestImmunity + comp.FoodImmunity - comp.MaximumImmunity);
        var restExcess = Math.Min(comp.RestImmunity, excess);
        comp.RestImmunity -= restExcess;
        comp.FoodImmunity = Math.Max(0f, comp.FoodImmunity - (excess - restExcess));
        comp.Immunity = Math.Clamp(comp.BaseImmunity + comp.RestImmunity + comp.FoodImmunity, 0f, comp.MaximumImmunity);
    }

    private float GetBedBonus(EntityUid uid, MedievalImmunityComponent comp, out bool upgraded)
    {
        upgraded = false;
        if (!TryComp<BuckleComponent>(uid, out var buckle) || buckle.BuckledTo is not { } bed ||
            !TryComp<StrapComponent>(bed, out var strap) || strap.Position != StrapPosition.Down ||
            !HasComp<HealOnBuckleComponent>(bed))
            return 0f;
        upgraded = TryComp<MedievalPlagueHealStrappedComponent>(bed, out var heal) && heal.Level >= 2;
        return upgraded ? comp.UpgradedBedBonus : comp.BedBonus;
    }

    private static float Increasing(float value, float minimum)
        => minimum <= 0f ? 1f : Math.Clamp(value / minimum, 0f, 1f);

    private static float Decreasing(float value, float threshold, float maximum)
        => value <= threshold ? 1f : maximum <= threshold ? 0f : Math.Clamp((maximum - value) / (maximum - threshold), 0f, 1f);

    private string Describe(EntityUid uid, MedievalImmunityComponent comp)
    {
        Refresh(uid, comp);
        var strength = comp.Immunity < comp.WeakThreshold ? "weak" : comp.Immunity >= comp.StrongThreshold ? "strong" : "normal";
        var causes = new List<string>();
        if (comp.HungerFactor < 1f) causes.Add(Loc.GetString("medieval-immunity-hunger"));
        if (comp.HydrationFactor < 1f) causes.Add(Loc.GetString("medieval-immunity-thirst"));
        if (comp.RestFactor < 1f) causes.Add(Loc.GetString("medieval-immunity-tired"));
        if (comp.CleanlinessFactor < 1f) causes.Add(Loc.GetString("medieval-immunity-dirty"));
        if (comp.RestImmunity > 0f) causes.Add(Loc.GetString("medieval-immunity-rest"));
        if (comp.FoodImmunity > 0f) causes.Add(Loc.GetString("medieval-immunity-food"));
        var text = Loc.GetString("medieval-immunity-" + strength);
        if (causes.Count > 0) text += " " + string.Join(", ", causes) + ".";
        if (TryComp<MedievalPlaguePatientComponent>(uid, out var patient))
            text += " " + Loc.GetString(patient.BurdenRate < 0 ? "medieval-immunity-improving" : patient.BurdenRate > 0 ? "medieval-immunity-worsening" : "medieval-immunity-stable");
        return text;
    }

    private void OnExamined(EntityUid uid, MedievalImmunityComponent comp, ExaminedEvent args)
    {
        if (args.Examiner == uid) args.PushText(Describe(uid, comp));
    }

    private void OnGetVerbs(Entity<MedievalImmunityComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (args.User != ent.Owner || !args.CanInteract) return;
        var uid = ent.Owner;
        var comp = ent.Comp;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString("medieval-immunity-check"),
            Act = () => _popup.PopupEntity(Describe(uid, comp), uid, uid),
        });
    }
}
