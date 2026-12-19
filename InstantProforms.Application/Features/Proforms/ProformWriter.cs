using FluentValidation;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Security;
using InstantProforms.Application.Features.Proforms.CreateProform;
using InstantProforms.Domain.Entities;
using InstantProforms.Domain.Enums;

namespace InstantProforms.Application.Features.Proforms;

internal static class ProformWriter
{
    public static void Apply(Proform proform, CreateProformCommand data, ISecretProtector protector,
        DateTime now, Client? defaults = null)
    {
        var existing = proform.Items.ToDictionary(x => x.Id);
        var ids = new HashSet<Guid>();
        if (data.Items.Any(line => line.Id is Guid id && (!existing.ContainsKey(id) || !ids.Add(id))))
        {
            throw new ValidationException([new("Items", "Each existing item must belong to this quotation and appear only once.")]);
        }

        var identification = string.IsNullOrWhiteSpace(data.ClientIdentificationNumber)
            ? defaults?.IdentificationNumber
            : SensitiveValueNormalizer.NormalizeIdentificationNumber(data.ClientIdentificationNumber);
        proform.ClientId = data.ClientId;
        proform.ClientName = Clean(data.ClientName) ?? defaults?.Name ?? string.Empty;
        proform.ClientEmail = Clean(data.ClientEmail) ?? defaults?.Email;
        proform.ClientPhone = Clean(data.ClientPhone) ?? defaults?.Phone;
        proform.ClientIdentificationType = data.ClientIdentificationType ?? defaults?.IdentificationType;
        proform.ClientIdentificationNumber = identification;
        proform.ClientIdentificationNumberEncrypted = string.IsNullOrWhiteSpace(identification)
            ? null : protector.Protect(identification);
        proform.Location = Clean(data.Location) ?? Clean(data.Notes);
        proform.InternalNotes = Clean(data.InternalNotes);
        proform.ServiceDescription = Clean(data.ServiceDescription);
        proform.ScopeOfWork = Clean(data.ScopeOfWork);
        proform.ServiceConditions = Clean(data.ServiceConditions);
        proform.PaymentConditions = Clean(data.PaymentConditions);
        proform.Currency = data.Currency ?? ProformCurrency.Colones;
        proform.Status = ProformStatus.Draft;

        var order = 0;
        foreach (var line in data.Items)
        {
            ProformItem item;
            if (line.Id is Guid id)
            {
                item = existing[id];
                existing.Remove(id);
                item.UpdatedAtUtc = now;
            }
            else
            {
                // EF generates the key when it starts tracking the new line.
                item = new ProformItem { ProformId = proform.Id, CreatedAtUtc = now };
                proform.Items.Add(item);
            }
            item.SortOrder = ++order;
            item.Description = line.Description;
            item.Quantity = line.Quantity;
            item.UnitPrice = line.UnitPrice;
            item.Total = decimal.Round(line.Quantity * line.UnitPrice, 2);
        }
        foreach (var removed in existing.Values)
        {
            proform.Items.Remove(removed);
        }

        proform.Subtotal = proform.Items.Sum(x => x.Total);
        proform.TaxAmount = decimal.Round(proform.Subtotal * (proform.TaxPercentage / 100m), 2);
        proform.Total = proform.Subtotal + proform.TaxAmount;
    }

    public static CreateProformResponse ToResponse(Proform proform) => new(
        proform.Id, proform.Number, proform.Currency.ToString(), proform.Status.ToString(),
        proform.Subtotal, proform.TaxPercentage, proform.TaxAmount, proform.Total);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
