// SPDX-License-Identifier: MPL-2.0
namespace Aquavelle.Application.Exceptions;

// A recoverable local-storage failure with a message safe to show in the startup UI.
public sealed class LocalStorageException(string message) : InvalidOperationException(message) { }
