"""Helpers for the invoice export."""


def parse_invoice_number(text):
    """Return the number of an invoice from a line such as 'Invoice 2026-0042'."""
    return text.split()[-1]


def format_total(cents):
    """Format an amount in cents as euros with two decimals."""
    return f"{cents / 100:.2f} EUR"
