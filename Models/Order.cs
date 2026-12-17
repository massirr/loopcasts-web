using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;


namespace LoopCastsWeb.Models;

public class Order
{
    // [BindNever] = the form can never set this (no "IsPaid=true" sent by a crafted POST)
    [BindNever] public int Id { get; set; }
    [Required(ErrorMessage = "Enter your name.")]
    [StringLength(100, ErrorMessage = "Keep your name under 100 characters.")]
    public string Name { get; set; } = "";
    [Required(ErrorMessage = "Enter your e-mail address.")]
    [EmailAddress(ErrorMessage = "Enter an e-mail address like name@company.com.")]
    [StringLength(254, ErrorMessage = "This e-mail address is too long.")]
    public string Email { get; set; } = "";
    [Required(ErrorMessage = "Choose your country.")]
    public string Country { get; set; } = "";

    // Company details: only required when IsCompany is true (checked in Order.cshtml.cs)
    [Display(Name = "I'm ordering for a company")]
    public bool IsCompany { get; set; }
    [StringLength(100, ErrorMessage = "Keep the company name under 100 characters.")]
    public string? Company { get; set; }
    [Display(Name = "VAT number")]
    [StringLength(30, ErrorMessage = "Enter a VAT number like BE0123456789.")]
    public string? VatNumber { get; set; }
    [StringLength(200, ErrorMessage = "Keep the address under 200 characters.")]
    public string? Address { get; set; }

    // VIES check of the VAT number (#33). Null = no check needed (private, Belgium, outside the EU).
    // NotVerified = VIES was down: 21% charged, Marieke checks later (Admin → Orders).
    [BindNever] public VatCheck? VatCheckResult { get; set; }
    [BindNever] public DateTime? VatCheckedAt { get; set; }
    [BindNever] public string? VatCheckName { get; set; }     // company name VIES returned, if the country shares it
    public string PlanCode { get; set; } = "";
    // Single-course plan only: which course (#56). Checked in Order.cshtml.cs: must be a live course, else null.
    public int? CourseId { get; set; }
    [BindNever, ValidateNever] public Course? Course { get; set; }
    [BindNever] public decimal Price { get; set; }
    [BindNever] public DateTime CreatedAt { get; set; }
    [BindNever] public bool IsPaid { get; set; }
    [BindNever] public DateTime? PaidAt { get; set; }
    // #159: set when Marieke approved a refund (the gate, ADR 0008); the order's accounts are switched off then
    [BindNever] public DateTime? RefundedAt { get; set; }
    // #214: set when Stripe refused (or never got) the approved refund; cleared when a retry works or Finance confirms
    // it was refunded in the Stripe dashboard. The refund decision itself (RefundedAt, access off) stands.
    [BindNever] public DateTime? RefundFailedAt { get; set; }
    /// #188: the one status every page shows for an order (a refund wins over paid). Get-only: not a column.
    /// #214: a refund Stripe refused is not "Refunded" yet.
    public string State => RefundedAt is not null ? (RefundFailedAt is not null ? RefundFailed : Refunded) : IsPaid ? Paid : Waiting;
    public const string Refunded = "Refunded", RefundFailed = "Refund failed", Paid = "Paid", Waiting = "Waiting";

    // Secret part of the /Pay and /OrderThanks URLs: ids are 1, 2, 3..., so without it anyone could open other orders
    [BindNever] public string AccessKey { get; set; } = "";

    // The payment provider's id for this order (Stripe Checkout session "cs_..."), set when the customer goes to checkout
    [BindNever] public string? PaymentId { get; set; }

    public bool Opens(string? key) => AccessKey.Length > 0 && key == AccessKey;

    /// What the customer bought, as shown everywhere: "Single course: <title>" or the plan name. Needs Course loaded.
    public string ProductName => Plans.Describe(PlanCode, Course?.Title);

}

public enum VatCheck { Valid, Invalid, NotVerified }
